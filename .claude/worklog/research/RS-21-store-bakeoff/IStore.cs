namespace Bakeoff;

/// <summary>One adapter per engine. Every query returns a single logical row count compared across stores.</summary>
public interface IStore : IDisposable
{
    string Name { get; }
    /// <summary>Package and engine versions, filled once the engine has been opened.</summary>
    string Version { get; }
    /// <summary>The store's own folder; everything on disk for this store lives under it.</summary>
    string DbDir { get; }

    /// <summary>M1: create an empty database, load nodes.csv/edges.csv, build indexes. Leaves it open read-write.</summary>
    void CreateAndLoad(DataMeta meta);
    void OpenReadWrite();
    void OpenReadOnly();
    void Close();
    (long nodes, long edges) Counts();

    /// <summary>M2: upsert delta_nodes.csv, delete all outgoing edges of those nodes, insert delta_edges.csv; one transaction. Returns edges inserted.</summary>
    long ApplyDelta(DataMeta meta);
    /// <summary>M3: returns rows read (expected 1) after materialising every column.</summary>
    long PointLookup(string doc, string uid);
    /// <summary>M4: distinct nodes reachable over 1..3 outgoing edges of any kind, start excluded.</summary>
    long ThreeHop(long startId);
    /// <summary>M5: distinct Elements reachable via HAS_CONNECTOR/CONNECTED_TO in either direction, start excluded.</summary>
    long SystemTrace(long equipmentId);
    /// <summary>M6: number of (room, category) groups for Elements ON_LEVEL the level and IN_ROOM a room; also returns sum of counts.</summary>
    (long groups, long total) PerRoomCategory(long levelId);
    /// <summary>M7: (host Duct on level, linked Structural Framing) pairs whose bboxes intersect.</summary>
    long SpatialJoin(long levelId);
    /// <summary>M9: with the store opened read-only, attempt a write. Returns (refused, message) per attempt label.</summary>
    List<(string attempt, bool refused, string message)> TryWrites(string scratchDir);
}

public static class Num
{
    /// <summary>sum() comes back as HUGEINT/INT128 (System.Numerics.BigInteger) from DuckDB and Ladybug.</summary>
    public static long ToLong(object? v) => v switch
    {
        null => 0,
        System.Numerics.BigInteger b => (long)b,
        _ => Convert.ToInt64(v, System.Globalization.CultureInfo.InvariantCulture),
    };
}
