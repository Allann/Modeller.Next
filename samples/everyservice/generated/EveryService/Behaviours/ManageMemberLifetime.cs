namespace EveryService;

public static class ManageMemberLifetime
{
    public static MemberStage ActivateMember(
        MemberStage current,
        MemberActivationFacts facts) =>
        current == MemberStage.MemberPendingActivation && MemberActivation.Determine(facts)
            ? MemberStage.MemberActive
            : current;

    public static MemberStage SuspendMember(
        MemberStage current,
        MemberActivationFacts facts) =>
        current == MemberStage.MemberActive && MemberActivation.Determine(facts)
            ? MemberStage.MemberSuspended
            : current;

    public static MemberStage DeactivateMember(
        MemberStage current,
        MemberActivationFacts facts) =>
        current == MemberStage.MemberActive && MemberActivation.Determine(facts)
            ? MemberStage.MemberDeactivated
            : current;

    public static MemberStage ReactivateSuspendedMember(
        MemberStage current,
        MemberActivationFacts facts) =>
        current == MemberStage.MemberSuspended && MemberActivation.Determine(facts)
            ? MemberStage.MemberActive
            : current;

    public static MemberStage ReactivateDeactivatedMember(
        MemberStage current,
        MemberActivationFacts facts) =>
        current == MemberStage.MemberDeactivated && MemberActivation.Determine(facts)
            ? MemberStage.MemberActive
            : current;

    public static MemberStage BanMember(
        MemberStage current,
        MemberActivationFacts facts) =>
        current == MemberStage.MemberActive && MemberActivation.Determine(facts)
            ? MemberStage.MemberBanned
            : current;
}
