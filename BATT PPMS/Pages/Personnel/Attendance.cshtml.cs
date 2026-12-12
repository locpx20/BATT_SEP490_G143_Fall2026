using System.Globalization;
using BATT_PPMS.Helpers;
using BATT_PPMS.Models;
using BATT_PPMS.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace BATT_PPMS.Pages.Personnel
{
    public class AttendanceModel : BasePageModel
    {
        private readonly ProductionManagementDbContext _context;

        public AttendanceModel(ProductionManagementDbContext context)
        {
            _context = context;
        }

        [BindProperty(SupportsGet = true)]
        public string? Month { get; set; }

        public int SelectedYear { get; private set; }
        public int SelectedMonth { get; private set; }
        public string MonthInputValue => $"{SelectedYear:D4}-{SelectedMonth:D2}";
        public int DaysInMonth { get; private set; }
        public List<DayHeader> Days { get; private set; } = new();
        public List<WorkerAttendanceRow> Rows { get; private set; } = new();

        public sealed record DayHeader(int Day, DateOnly Date, string WeekdayShort, bool IsWeekend);

        public sealed class WorkerAttendanceRow
        {
            public int UserId { get; init; }
            public string FullName { get; init; } = "";
            public string RoleLabel { get; init; } = "Nhân viên Sản xuất";
            public Dictionary<int, decimal> DailyCredits { get; init; } = new();
            public decimal TotalCredits { get; set; }
            public int FullShiftCount { get; set; }
            public int HalfShiftCount { get; set; }
            public int AbsentShiftCount { get; set; }
        }

        public async Task<IActionResult> OnGetAsync()
        {
            var check = RequireRole(RoleConstants.Owner, RoleConstants.Manager);
            if (check != null) return check;

            var now = ProductionFlow.Now;
            var today = DateOnly.FromDateTime(now);

            SelectedYear = now.Year;
            SelectedMonth = now.Month;
            if (!string.IsNullOrWhiteSpace(Month) &&
                DateTime.TryParseExact(Month.Trim(), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) &&
                parsed.Year is >= 2000 and <= 2100)
            {
                SelectedYear = parsed.Year;
                SelectedMonth = parsed.Month;
            }

            DaysInMonth = DateTime.DaysInMonth(SelectedYear, SelectedMonth);
            var monthStart = new DateOnly(SelectedYear, SelectedMonth, 1);
            var monthEnd = new DateOnly(SelectedYear, SelectedMonth, DaysInMonth);

            Days = Enumerable.Range(1, DaysInMonth).Select(d =>
            {
                var date = new DateOnly(SelectedYear, SelectedMonth, d);
                var dow = date.DayOfWeek;
                var label = dow switch
                {
                    DayOfWeek.Monday => "T2",
                    DayOfWeek.Tuesday => "T3",
                    DayOfWeek.Wednesday => "T4",
                    DayOfWeek.Thursday => "T5",
                    DayOfWeek.Friday => "T6",
                    DayOfWeek.Saturday => "T7",
                    _ => "CN"
                };
                return new DayHeader(d, date, label, dow is DayOfWeek.Saturday or DayOfWeek.Sunday);
            }).ToList();

            // Lấy danh sách nhân viên sản xuất (Staff)
            var staffUsers = await _context.Users.AsNoTracking()
                .Where(u => u.Role.RoleName == RoleConstants.Staff && u.Status == StatusConstants.Active)
                .OrderBy(u => u.FullName)
                .Select(u => new { u.UserId, u.FullName })
                .ToListAsync();

            var assignments = await _context.PersonnelAssignments.AsNoTracking()
                .Where(a => a.AssignmentDate >= monthStart && a.AssignmentDate <= monthEnd
                    && a.StaffId.HasValue
                    && a.Shift != null
                    && a.Status != "Cancelled"
                    && a.Staff != null
                    && a.Staff.Role.RoleName == RoleConstants.Staff)
                .Select(a => new
                {
                    StaffId = a.StaffId!.Value,
                    StaffName = a.Staff!.FullName,
                    a.AssignmentDate,
                    Shift = a.Shift!
                })
                .ToListAsync();

            // Đảm bảo vẫn hiển thị nhân viên sản xuất từng có phân công trong tháng dù tài khoản đã ngưng
            var staffDict = staffUsers.ToDictionary(u => u.UserId, u => u.FullName);
            foreach (var a in assignments)
            {
                if (!staffDict.ContainsKey(a.StaffId))
                    staffDict[a.StaffId] = a.StaffName;
            }

            var workerIds = staffDict.Keys.ToArray();

            var dayOffPlans = (await _context.ShiftProductionPlans.AsNoTracking()
                .Where(p => p.PlanDate >= monthStart && p.PlanDate <= monthEnd && p.IsDayOff)
                .Select(p => new { p.PlanDate, p.Shift })
                .ToListAsync())
                .Select(p => (p.PlanDate, p.Shift))
                .ToHashSet();

            var absenceList = new List<(int WorkerId, DateOnly ShiftDate, string Shift, DateTime StoppedAt)>();
            try
            {
                var rows = await _context.ShiftWorkerAbsences.AsNoTracking()
                    .Where(ab => ab.ShiftDate >= monthStart && ab.ShiftDate <= monthEnd
                        && workerIds.Contains(ab.WorkerId)
                        && ab.Status == "Approved")
                    .Select(ab => new { ab.WorkerId, ab.ShiftDate, ab.Shift, ab.StoppedAt })
                    .ToListAsync();
                absenceList = rows.Select(r => (r.WorkerId, r.ShiftDate, r.Shift, r.StoppedAt)).ToList();
            }
            catch (SqlException ex) when (ex.Number == 207)
            {
                // DB cũ chưa có cột Status trên bảng ShiftWorkerAbsence: mặc định mọi bản ghi là đã duyệt
                var rows = await _context.ShiftWorkerAbsences.AsNoTracking()
                    .Where(ab => ab.ShiftDate >= monthStart && ab.ShiftDate <= monthEnd
                        && workerIds.Contains(ab.WorkerId))
                    .Select(ab => new { ab.WorkerId, ab.ShiftDate, ab.Shift, ab.StoppedAt })
                    .ToListAsync();
                absenceList = rows.Select(r => (r.WorkerId, r.ShiftDate, r.Shift, r.StoppedAt)).ToList();
            }
            catch (SqlException ex) when (ex.Number == 208)
            {
                // DB chưa có bảng ShiftWorkerAbsence
            }

            var absenceLookup = absenceList
                .GroupBy(ab => (ab.WorkerId, ab.ShiftDate, ab.Shift))
                .ToDictionary(g => g.Key, g => g.OrderBy(x => x.StoppedAt).First());

            var assignmentByWorker = assignments
                .GroupBy(a => a.StaffId)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(x => (x.AssignmentDate, x.Shift)).Distinct().ToList());

            Rows = staffDict
                .OrderBy(kv => kv.Value, StringComparer.Create(CultureInfo.GetCultureInfo("vi-VN"), true))
                .Select(kv =>
                {
                    var row = new WorkerAttendanceRow
                    {
                        UserId = kv.Key,
                        FullName = kv.Value
                    };

                    if (assignmentByWorker.TryGetValue(kv.Key, out var workerShifts))
                    {
                        foreach (var (date, shift) in workerShifts)
                        {
                            if (date > today) continue;
                            if (dayOffPlans.Contains((date, shift))) continue;

                            decimal credit;
                            if (absenceLookup.TryGetValue((kv.Key, date, shift), out var absence))
                            {
                                var shiftStart = ProductionFlow.ShiftStart(date, shift);
                                if (shiftStart.HasValue && absence.StoppedAt > shiftStart.Value)
                                {
                                    credit = 0.5m;
                                    row.HalfShiftCount++;
                                }
                                else
                                {
                                    credit = 0m;
                                    row.AbsentShiftCount++;
                                }
                            }
                            else
                            {
                                credit = 1m;
                                row.FullShiftCount++;
                            }

                            if (credit > 0m)
                            {
                                row.DailyCredits[date.Day] = row.DailyCredits.GetValueOrDefault(date.Day) + credit;
                                row.TotalCredits += credit;
                            }
                        }
                    }

                    return row;
                })
                .ToList();

            return Page();
        }
    }
}
