namespace LedgerKit;

public sealed class Journal
{
    /// <summary>Records a shipment receipt against its tracking identifier.</summary>
    public void Append(Guid trackingId) { }

    /// <summary>Stores an operator annotation in the log.</summary>
    public void Append(string note) { }

    /// <summary>Discards an abandoned checkpoint.</summary>
    public void Rewind() { }
}

public interface ICommitFeed
{
    /// <summary>Raised when a durable checkpoint has been sealed.</summary>
    event EventHandler Sealed;
}

/// <summary>Provides replay notifications for recovery workers.</summary>
public interface IRecoveryFeed : ICommitFeed
{
    void Replay();
}

public static class SequenceChecks
{
    /// <summary>Reads the final confirmed record from a sequence.</summary>
    public static T LastConfirmed<T>(this IReadOnlyList<T> records) => records[^1];
}
