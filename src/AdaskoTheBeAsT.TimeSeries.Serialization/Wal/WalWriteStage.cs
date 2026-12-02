namespace AdaskoTheBeAsT.TimeSeries.Serialization;

internal enum WalWriteStage
{
    HeaderWritten,
    PayloadWritten,
    TagWritten,
    BeforeFlush,
    AfterFlush,
}
