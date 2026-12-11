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
/// The events of one case on one topic carry numbers without gaps (<c>CaseSeq</c>): each topic counts on its own,
/// and each case starts at 1. A reader keeps, on its own record and for each topic it reads, the case the record
/// follows and the number of the last event it applied, and asks this class what to do with the next.
/// </summary>
public static class CaseSeqGuard
{
    /// <summary>For the events of the one case the mark belongs to.</summary>
    public static CaseSeqVerdict Check(long mark, long caseSeq) =>
        caseSeq <= mark ? CaseSeqVerdict.Drop : caseSeq == mark + 1 ? CaseSeqVerdict.Apply : CaseSeqVerdict.Gap;

    /// <summary>
    /// For a record that can meet more than one case in its life, because its business key is used again once a
    /// case has closed: an event of a case other than the one the record follows is dropped, whatever its number.
    /// The record starts to follow a case through <see cref="Follows"/>.
    /// </summary>
    public static CaseSeqVerdict Check(Guid followedCaseId, long mark, Guid caseId, long caseSeq) =>
        caseId == followedCaseId ? Check(mark, caseSeq) : CaseSeqVerdict.Drop;

    /// <summary>
    /// Whether a record takes the case of a <c>CaseStarted</c> event as the one it follows: it follows none yet, or
    /// this case started after the one it follows. Its mark then becomes the number of that event. A start that
    /// arrives late, of a case older than the one followed, changes nothing.
    /// </summary>
    public static bool Follows(Guid? followedCaseId, DateTime? followedStartedAtUtc, Guid caseId, DateTime startedAtUtc) =>
        followedCaseId is null || (caseId != followedCaseId && (followedStartedAtUtc is null || startedAtUtc > followedStartedAtUtc));
}
