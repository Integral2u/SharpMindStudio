using SharpMind.Core;

namespace SharpMind.Studio.Core.Work;

/// <summary>
/// Clock tools shared by Chat and Work. The turn prompt already carries the
/// current date, so this is the fallback for an exact time later in a long
/// conversation.
/// </summary>
public sealed class SystemClockTools
{
    [ToolDesc("Returns the current local date and time, the time zone and the UTC time.")]
    public static string GetCurrentDateTime()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        return $"Local: {now:yyyy-MM-dd HH:mm:ss zzz} ({TimeZoneInfo.Local.Id}). "
            + $"UTC: {now.UtcDateTime:yyyy-MM-dd HH:mm:ss}Z.";
    }
}
