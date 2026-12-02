using LedgerKit;

namespace LedgerJobs;

public sealed class ImportRun
{
    public void Execute(Journal journal, Guid shipment, int[] records)
    {
        journal.Append(shipment);
        journal.Append("operator override");
        _ = records.LastConfirmed();
        _ = SequenceChecks.LastConfirmed<int>(records);
        Action deferred = journal.Rewind;
        _ = nameof(Journal.Rewind);
    }
}
