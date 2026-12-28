namespace EveryService;

public static class ManageQuoteAndJob
{
    public static QuoteStage SubmitQuote(
        QuoteStage current,
        QuoteAcceptanceFacts facts) =>
        current == QuoteStage.QuoteDraft && QuoteAcceptance.Determine(facts)
            ? QuoteStage.Submitted
            : current;

    public static QuoteStage AcceptQuote(
        QuoteStage current,
        QuoteAcceptanceFacts facts) =>
        current == QuoteStage.Submitted && QuoteAcceptance.Determine(facts)
            ? QuoteStage.Accepted
            : current;

    public static QuoteStage DeclineQuote(
        QuoteStage current,
        QuoteAcceptanceFacts facts) =>
        current == QuoteStage.Submitted && QuoteAcceptance.Determine(facts)
            ? QuoteStage.Declined
            : current;

    public static QuoteStage ExpireQuote(
        QuoteStage current,
        QuoteAcceptanceFacts facts) =>
        current == QuoteStage.Submitted && QuoteAcceptance.Determine(facts)
            ? QuoteStage.Expired
            : current;

    public static QuoteStage WithdrawQuote(
        QuoteStage current,
        QuoteAcceptanceFacts facts) =>
        current == QuoteStage.Submitted && QuoteAcceptance.Determine(facts)
            ? QuoteStage.QuoteWithdrawn
            : current;
}
