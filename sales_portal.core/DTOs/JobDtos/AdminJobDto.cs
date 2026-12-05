namespace sales_portal.core.DTOs;

/// <summary>The safe job view plus who owns it, for the admin job list.</summary>
public class AdminJobDto : JobDto
{
    public Guid UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
}
