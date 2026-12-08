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
    public string Status { get; set; } = "Approved";
    public int? ReviewedBy { get; set; }
    public DateTime? ReviewedAt { get; set; }
    public string? RejectionReason { get; set; }
}
