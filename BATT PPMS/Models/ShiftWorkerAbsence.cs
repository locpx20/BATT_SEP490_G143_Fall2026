namespace BATT_PPMS.Models;

public class ShiftWorkerAbsence
{
    public int Id { get; set; }
    public int WorkerId { get; set; }
    public DateOnly ShiftDate { get; set; }
    public string Shift { get; set; } = "";
    public DateTime StoppedAt { get; set; }
    public string Reason { get; set; } = "";
    public int? ReplacementId { get; set; }
    public int RecordedBy { get; set; }
    public DateTime RecordedAt { get; set; }
}
