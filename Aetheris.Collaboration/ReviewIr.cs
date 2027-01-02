namespace Aetheris.Collaboration;

public enum ReviewEntryKind { Comment, Issue, Proposal, Resolution }
public enum ReviewStatus { Open, Accepted, Rejected, Resolved, Superseded }

public sealed record ReviewIdentity
{
    public ReviewIdentity(string name, string? organization = null, string? email = null)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Review author name is required.", nameof(name));
        Name = name; Organization = organization; Email = email;
    }
    public string Name { get; }
    public string? Organization { get; }
    public string? Email { get; }
}

public sealed record StructuredProposalIr(
    string Property,
    string? CurrentValue,
    string ProposedValue,
    string? Units,
    string? Rationale);

public sealed record ReviewTargetIr(
    string SemanticReference,
    string SourcePath,
    string? CurrentEngineeringValue,
    IReadOnlyList<string> Capabilities,
    string? PresentationReference = null);

public sealed record ReviewEntryIr(
    string Id,
    ReviewEntryKind Kind,
    ReviewIdentity Author,
    DateOnly AuthoredDate,
    string Text,
    StructuredProposalIr? Proposal,
    int AuthoredOrder);

public sealed record ReviewThreadIr(
    string Id,
    ReviewTargetIr Target,
    ReviewStatus Status,
    IReadOnlyList<ReviewEntryIr> Entries,
    string Provenance)
{
    /// <summary>The issue in a few words. The identity stands in for it when the source gives none.</summary>
    public string? Title { get; init; }
    public ReviewRisk? Risk { get; init; }
    public ReviewViewIr? View { get; init; }
}

public enum ReviewRisk { Low, Medium, High }

/// <summary>Where on the model an issue is, and how to look at it: a point in millimetres, the side it is seen from, how
/// much of the model the picture shows, and the axis that a cut through the point is square to.</summary>
public sealed record ReviewViewIr(double X, double Y, double Z, string From = "Above", double? Span = null, char? Cut = null);

public sealed record ReviewIr(
    IReadOnlyList<ReviewThreadIr> Threads,
    string OrderingPolicy = "Authored source order; stable thread and entry identities are preserved.",
    string SchemaVersion = "aetheris-review-m0");

public sealed record ReviewCompilationResult(
    bool IsSuccess,
    ReviewIr? Review,
    IReadOnlyList<string> Diagnostics,
    IReadOnlyList<(int Start, int Length)> SourceRanges)
{
    public IReadOnlyList<ReviewSourceDiagnostic> SourceDiagnostics { get; init; } = [];
}
public sealed record ReviewSourceDiagnostic(string Code,string Message,Aetheris.Semantics.SemanticSourceSpan Span);
