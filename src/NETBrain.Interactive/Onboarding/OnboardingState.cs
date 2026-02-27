namespace NETBrain.Interactive.Onboarding;

public class OnboardingState
{
    public bool Completed { get; set; }
    public DateTime CompletedAt { get; set; }
    public string Language { get; set; } = "en";
    public bool PrivacyAccepted { get; set; }
    public bool TermsAccepted { get; set; }
    public DateTime? PrivacyAcceptedAt { get; set; }
    public DateTime? TermsAcceptedAt { get; set; }
}
