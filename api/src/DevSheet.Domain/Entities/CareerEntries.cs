namespace DevSheet.Domain.Entities;

public class WorkExperience
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Company { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Where the job was, as the user writes it ("Sofia, Bulgaria" or "Remote"). Empty when not given.</summary>
    public string Location { get; set; } = "";
    public DateOnly StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
    public string Description { get; set; } = "";
}

public class Education
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public string Institution { get; set; } = "";
    public string Degree { get; set; } = "";
    /// <summary>The subject studied ("Computer Science"). Empty when not given.</summary>
    public string FieldOfStudy { get; set; } = "";
    public DateOnly? StartDate { get; set; }
    public DateOnly? EndDate { get; set; }
}
