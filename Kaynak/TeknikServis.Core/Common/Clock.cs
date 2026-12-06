namespace TeknikServis.Core.Common;

/// <summary>Zaman kaynağı. Olay zamanları UTC, işletme günleri Türkiye yerel tarihidir.</summary>
public interface IClock
{
    DateTime UtcNow { get; }
    DateOnly Today { get; }
    DateTime ToLocal(DateTime utc);
    DateOnly ToLocalDate(DateTime utc);
    /// <summary>Yerel (Türkiye) tarih ve saatten UTC anı üretir.</summary>
    DateTime LocalToUtc(DateOnly date, TimeOnly time);
}

public sealed class SystemClock : IClock
{
    public static readonly TimeZoneInfo TurkeyZone = ResolveTurkeyZone();

    private static TimeZoneInfo ResolveTurkeyZone()
    {
        foreach (var id in new[] { "Turkey Standard Time", "Europe/Istanbul" })
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
            catch (TimeZoneNotFoundException) { }
            catch (InvalidTimeZoneException) { }
        }
        return TimeZoneInfo.CreateCustomTimeZone("TR+3", TimeSpan.FromHours(3), "Türkiye", "Türkiye");
    }

    public DateTime UtcNow => DateTime.UtcNow;

    public DateOnly Today => ToLocalDate(DateTime.UtcNow);

    public DateTime ToLocal(DateTime utc)
        => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TurkeyZone);

    public DateOnly ToLocalDate(DateTime utc) => DateOnly.FromDateTime(ToLocal(utc));

    public DateTime LocalToUtc(DateOnly date, TimeOnly time)
    {
        var local = DateTime.SpecifyKind(date.ToDateTime(time), DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(local, TurkeyZone);
    }
}
