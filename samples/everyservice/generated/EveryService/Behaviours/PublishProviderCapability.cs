namespace EveryService;

public static class PublishProviderCapability
{
    public static ServiceOfferingStage Apply(
        ServiceOfferingStage current,
        ProviderCapabilityPublicationFacts facts) =>
        current;
}
