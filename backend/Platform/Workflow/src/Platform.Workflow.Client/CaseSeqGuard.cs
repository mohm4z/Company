namespace Platform.Workflow.Client;

/// <summary>What to do with an event of a case, given the number of the last one the reader applied.</summary>
public enum CaseSeqVerdict
{
    /// <summary>The next one: apply it and move the mark.</summary>
    Apply,

    /// <summary>Seen already (a redelivery): leave it.</summary>
    Drop,

    /// <summary>Further ahead: one or more events were missed. Apply it, move the mark and report; never wait.</summary>
    Gap,
}

/// <summary>
/// The events of one case on one topic carry numbers without gaps (<c>CaseSeq</c>). A reader keeps, on its own
/// record, the number of the last one it applied, and asks this function what to do with the next.
/// </summary>
public static class CaseSeqGuard
{
    public static CaseSeqVerdict Check(long mark, long caseSeq) =>
        caseSeq <= mark ? CaseSeqVerdict.Drop : caseSeq == mark + 1 ? CaseSeqVerdict.Apply : CaseSeqVerdict.Gap;
}
