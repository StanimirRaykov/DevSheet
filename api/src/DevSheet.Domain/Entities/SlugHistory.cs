namespace DevSheet.Domain.Entities;

/// <summary>
/// A public address (<see cref="User.Slug"/>) someone stopped using. One row per address: a later release of the
/// same address updates it. While <see cref="UserId"/> points at a user with a published page, and nobody holds the
/// address now, visitors to it are sent to that user's current address. For <see cref="Cooldown"/> after
/// <see cref="ReleasedAt"/>, nobody else may take it. A deleted account leaves rows with no user: still held, no redirect.
/// </summary>
public class SlugHistory
{
    public static readonly TimeSpan Cooldown = TimeSpan.FromDays(90);

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Slug { get; set; } = "";
    public Guid? UserId { get; set; }
    public User? User { get; set; }
    public DateTime ReleasedAt { get; set; }
}
