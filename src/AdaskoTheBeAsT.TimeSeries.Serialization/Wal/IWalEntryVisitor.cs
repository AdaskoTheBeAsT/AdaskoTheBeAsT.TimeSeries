using System;

namespace AdaskoTheBeAsT.TimeSeries.Serialization;

internal interface IWalEntryVisitor
{
    void Visit(in WalEntryHeader header, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> integrityTag);
}
