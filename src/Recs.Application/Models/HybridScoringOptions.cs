namespace Recs.Application.Models;

public sealed class HybridScoringOptions
{
    public const string SectionName = "Hybrid";

    /// <summary>
    /// Weight applied to collaborative (Matrix Factorization) scores during hybrid blending.
    /// </summary>
    public float CollaborativeWeight { get; set; } = 0.7f;

    /// <summary>
    /// Weight applied to normalized content-based similarity scores during hybrid blending.
    /// </summary>
    public float ContentWeight { get; set; } = 0.3f;
}
