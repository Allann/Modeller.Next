namespace EveryService;

public static class ManageCommunityMembership
{
    public static CommunityMembershipStage Apply(
        CommunityMembershipStage current,
        CommunityMembershipEligibilityFacts facts) =>
        current;
}
