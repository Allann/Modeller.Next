namespace EveryService;

public static class ManageRecommendation
{
    public static RecommendationStage SubmitRecommendation(
        RecommendationStage current,
        RecommendationSubmissionFacts facts) =>
        current == RecommendationStage.RecommendationDraft && RecommendationSubmission.Determine(facts)
            ? RecommendationStage.PendingApproval
            : current;

    public static RecommendationStage ApproveRecommendation(
        RecommendationStage current,
        RecommendationSubmissionFacts facts) =>
        current == RecommendationStage.PendingApproval && RecommendationSubmission.Determine(facts)
            ? RecommendationStage.ApprovedPrivate
            : current;

    public static RecommendationStage PublishRecommendation(
        RecommendationStage current,
        RecommendationSubmissionFacts facts) =>
        current == RecommendationStage.ApprovedPrivate && RecommendationSubmission.Determine(facts)
            ? RecommendationStage.RecommendationPublishedScoped
            : current;

    public static RecommendationStage RejectRecommendation(
        RecommendationStage current,
        RecommendationSubmissionFacts facts) =>
        current == RecommendationStage.PendingApproval && RecommendationSubmission.Determine(facts)
            ? RecommendationStage.RecommendationRejected
            : current;

    public static RecommendationStage WithdrawRecommendation(
        RecommendationStage current,
        RecommendationSubmissionFacts facts) =>
        current == RecommendationStage.RecommendationPublishedScoped && RecommendationSubmission.Determine(facts)
            ? RecommendationStage.RecommendationWithdrawn
            : current;

    public static RecommendationStage InvalidateRecommendation(
        RecommendationStage current,
        RecommendationSubmissionFacts facts) =>
        current == RecommendationStage.RecommendationPublishedScoped && RecommendationSubmission.Determine(facts)
            ? RecommendationStage.Invalidated
            : current;
}
