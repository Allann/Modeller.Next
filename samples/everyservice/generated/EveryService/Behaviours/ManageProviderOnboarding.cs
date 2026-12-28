namespace EveryService;

public static class ManageProviderOnboarding
{
    public static ProviderOnboardingStage SubmitProviderOnboarding(
        ProviderOnboardingStage current,
        ProfessionalVerificationFacts facts) =>
        current == ProviderOnboardingStage.OnboardingInProgress && ProfessionalVerification.Determine(facts)
            ? ProviderOnboardingStage.OnboardingPendingReview
            : current;

    public static ProviderOnboardingStage ActivateProviderOnboarding(
        ProviderOnboardingStage current,
        ProfessionalVerificationFacts facts) =>
        current == ProviderOnboardingStage.OnboardingPendingReview && ProfessionalVerification.Determine(facts)
            ? ProviderOnboardingStage.OnboardingActivated
            : current;
}
