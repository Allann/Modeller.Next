namespace EveryService;

public static class ManageCommunityMembershipLifetime
{
    public static CommunityMembershipStage InviteCommunityMember(
        CommunityMembershipStage current,
        CommunityMembershipAcceptanceFacts facts) =>
        current == CommunityMembershipStage.MembershipInvited && CommunityMembershipAcceptance.Determine(facts)
            ? CommunityMembershipStage.MembershipRequested
            : current;

    public static CommunityMembershipStage ApproveCommunityMembership(
        CommunityMembershipStage current,
        CommunityMembershipAcceptanceFacts facts) =>
        current == CommunityMembershipStage.MembershipRequested && CommunityMembershipAcceptance.Determine(facts)
            ? CommunityMembershipStage.MembershipActive
            : current;

    public static CommunityMembershipStage LeaveCommunity(
        CommunityMembershipStage current,
        CommunityMembershipAcceptanceFacts facts) =>
        current == CommunityMembershipStage.MembershipActive && CommunityMembershipAcceptance.Determine(facts)
            ? CommunityMembershipStage.MembershipLeft
            : current;

    public static CommunityMembershipStage RemoveCommunityMember(
        CommunityMembershipStage current,
        CommunityMembershipAcceptanceFacts facts) =>
        current == CommunityMembershipStage.MembershipActive && CommunityMembershipAcceptance.Determine(facts)
            ? CommunityMembershipStage.MembershipRemoved
            : current;
}
