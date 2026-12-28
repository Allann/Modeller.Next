namespace EveryService;

public static class ManageConnection
{
    public static ConnectionStage ProposeConnection(
        ConnectionStage current,
        RecommendationSubmissionFacts facts) =>
        current == ConnectionStage.ConnectionDraft && RecommendationSubmission.Determine(facts)
            ? ConnectionStage.Proposed
            : current;

    public static ConnectionStage AcceptConnection(
        ConnectionStage current,
        RecommendationSubmissionFacts facts) =>
        current == ConnectionStage.Proposed && RecommendationSubmission.Determine(facts)
            ? ConnectionStage.AcceptedPrivate
            : current;

    public static ConnectionStage PublishConnectionScope(
        ConnectionStage current,
        RecommendationSubmissionFacts facts) =>
        current == ConnectionStage.AcceptedPrivate && RecommendationSubmission.Determine(facts)
            ? ConnectionStage.ConnectionPublishedScoped
            : current;

    public static ConnectionStage RejectConnection(
        ConnectionStage current,
        RecommendationSubmissionFacts facts) =>
        current == ConnectionStage.Proposed && RecommendationSubmission.Determine(facts)
            ? ConnectionStage.ConnectionRejected
            : current;

    public static ConnectionStage RevokeConnection(
        ConnectionStage current,
        RecommendationSubmissionFacts facts) =>
        current == ConnectionStage.ConnectionPublishedScoped && RecommendationSubmission.Determine(facts)
            ? ConnectionStage.Revoked
            : current;
}
