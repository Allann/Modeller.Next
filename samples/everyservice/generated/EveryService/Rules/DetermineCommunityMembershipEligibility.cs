namespace EveryService;

public sealed record CommunityMembershipEligibilityFacts(
    bool MemberIsNotBlocked
);

public static class CommunityMembershipEligibility
{
    public static bool Determine(CommunityMembershipEligibilityFacts facts) =>
        facts.MemberIsNotBlocked;
}
