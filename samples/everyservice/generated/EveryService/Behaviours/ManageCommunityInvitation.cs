namespace EveryService;

public static class ManageCommunityInvitation
{
    public static CommunityInvitationStage AcceptCommunityInvitation(
        CommunityInvitationStage current,
        CommunityMembershipAcceptanceFacts facts) =>
        current == CommunityInvitationStage.InvitationPending && CommunityMembershipAcceptance.Determine(facts)
            ? CommunityInvitationStage.InvitationAccepted
            : current;

    public static CommunityInvitationStage DeclineCommunityInvitation(
        CommunityInvitationStage current,
        CommunityMembershipAcceptanceFacts facts) =>
        current == CommunityInvitationStage.InvitationPending && CommunityMembershipAcceptance.Determine(facts)
            ? CommunityInvitationStage.InvitationDeclined
            : current;

    public static CommunityInvitationStage ExpireCommunityInvitation(
        CommunityInvitationStage current,
        CommunityMembershipAcceptanceFacts facts) =>
        current == CommunityInvitationStage.InvitationPending && CommunityMembershipAcceptance.Determine(facts)
            ? CommunityInvitationStage.InvitationExpired
            : current;
}
