namespace EndPointBlank;

/// <summary>How request, response, log and error reports are sent to EndPointBlank.</summary>
public enum LogMode
{
    /// <summary>Each report is sent as it is written (the default).</summary>
    Direct,

    /// <summary>Reports are queued and sent by <see cref="EndPointBlankOptions.WorkerCount"/> background workers, up to four per request.</summary>
    Delayed,
}
