using System.Collections.Concurrent;
using Avalonia.Media;

namespace AcrfAnnotationTool.Controls;

public static partial class ArcIcons
{
    private static readonly ConcurrentDictionary<string, Geometry> s_builtIn = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Geometry> s_parsed = new(StringComparer.Ordinal);
    private static int s_parsedCount;
    private const int MaxParsedCache = 1024;

    public static Geometry ArrowLeftRight => Get("arrow-left-right", "M8 3 4 7l4 4 M4 7h16 M16 21l4-4-4-4 M20 17H4");
    public static Geometry FileCheck => Get("file-check", "M6 22a2 2 0 0 1-2-2V4a2 2 0 0 1 2-2h8a2.4 2.4 0 0 1 1.704.706l3.588 3.588A2.4 2.4 0 0 1 20 8v12a2 2 0 0 1-2 2z M14 2v5a1 1 0 0 0 1 1h5 M9 15l2 2 4-4");
    public static Geometry Github => Get("github", "M15 22v-4a4.8 4.8 0 0 0-1-3.5c3 0 6-2 6-5.5.08-1.25-.27-2.48-1-3.5.28-1.15.28-2.35 0-3.5 0 0-1 0-3 1.5-2.64-.5-5.36-.5-8 0C6 2 5 2 5 2c-.3 1.15-.3 2.35 0 3.5A5.403 5.403 0 0 0 4 9c0 3.5 3 5.5 6 5.5-.39.49-.68 1.05-.85 1.65-.17.6-.22 1.23-.15 1.85v4 M9 18c-4.51 2-5-2-7-2");
    public static Geometry MoveHorizontal => Get("move-horizontal", "M18 8l4 4-4 4 M2 12h20 M6 8l-4 4 4 4");
    public static Geometry MoveVertical => Get("move-vertical", "M12 2v20 M8 18l4 4 4-4 M8 6l4-4 4 4");
    public static Geometry Save => Get("save", "M15.2 3a2 2 0 0 1 1.4.6l3.8 3.8a2 2 0 0 1 .6 1.4V19a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z M17 21v-7a1 1 0 0 0-1-1H8a1 1 0 0 0-1 1v7 M7 3v4a1 1 0 0 0 1 1h7");
    public static Geometry Scissors => Get("scissors", "M3 6a3 3 0 1 0 6 0a3 3 0 1 0 -6 0z M8.12 8.12 12 12 M20 4 8.12 15.88 M3 18a3 3 0 1 0 6 0a3 3 0 1 0 -6 0z M14.8 14.8 20 20");

    private static Geometry Get(string name, string data) => s_builtIn.GetOrAdd(name, static (_, d) => StreamGeometry.Parse(d), data);

    /// <summary>Parses arbitrary 24x24 SVG path data (cached by content, bounded to prevent unbounded growth).</summary>
    public static Geometry Parse(string data)
    {
        if (s_parsed.TryGetValue(data, out var cached))
        {
            return cached;
        }
        var geometry = StreamGeometry.Parse(data);
        if (Volatile.Read(ref s_parsedCount) < MaxParsedCache)
        {
            if (s_parsed.TryAdd(data, geometry))
            {
                Interlocked.Increment(ref s_parsedCount);
                return geometry;
            }
            if (s_parsed.TryGetValue(data, out var existing))
            {
                return existing;
            }
        }
        return geometry;
    }
}
