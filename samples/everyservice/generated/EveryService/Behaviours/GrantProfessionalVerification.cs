namespace EveryService;

public static class GrantProfessionalVerification
{
    public static MemberStage Apply(
        MemberStage current,
        ProfessionalVerificationFacts facts) =>
        current;
}
