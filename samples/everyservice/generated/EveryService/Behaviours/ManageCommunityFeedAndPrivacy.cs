namespace EveryService;

public static class ManageCommunityFeedAndPrivacy
{
    public static CommunityStage MakeCommunityUnlisted(
        CommunityStage current,
        CommunityFeedPublicationFacts facts) =>
        current == CommunityStage.PrivateGroup && CommunityFeedPublication.Determine(facts)
            ? CommunityStage.UnlistedGroup
            : current;

    public static CommunityStage MakeCommunityDiscoverable(
        CommunityStage current,
        CommunityFeedPublicationFacts facts) =>
        current == CommunityStage.UnlistedGroup && CommunityFeedPublication.Determine(facts)
            ? CommunityStage.DiscoverableGroup
            : current;
}
