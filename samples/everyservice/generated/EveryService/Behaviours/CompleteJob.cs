namespace EveryService;

public static class CompleteJob
{
    public static JobStage StartJob(
        JobStage current,
        object facts) =>
        current == JobStage.Scheduled
            ? JobStage.InProgress
            : current;

    public static JobStage CompleteJobAsProvider(
        JobStage current,
        object facts) =>
        current == JobStage.InProgress
            ? JobStage.CompletedByProvider
            : current;

    public static JobStage ConfirmJobAsConsumer(
        JobStage current,
        object facts) =>
        current == JobStage.CompletedByProvider
            ? JobStage.Confirmed
            : current;
}
