namespace FreshMilk.API.Models.Activity;

public class UserMenuActivity
{
    public long ActivityId { get; set; }
    public long UserId { get; set; }
    public string Role { get; set; } = string.Empty;
    public string MenuName { get; set; } = string.Empty;
    public string? ScreenName { get; set; }
    public DateTime EnteredAt { get; set; }
    public DateTime? ExitedAt { get; set; }
    public int DurationSeconds { get; set; }
}
