using System.Reflection;

namespace NETBrain.Interactive.Onboarding;

public static class LegalDocuments
{
    public static string GetPrivacyPolicy()
        => LoadEmbeddedResource("privacy_policy.md");

    public static string GetTermsAndConditions()
        => LoadEmbeddedResource("terms_and_conditions.md");

    private static string LoadEmbeddedResource(string fileName)
    {
        var assembly = Assembly.GetExecutingAssembly();
        var resourceName = $"NETBrain.Interactive.Onboarding.Legal.{fileName}";

        using var stream = assembly.GetManifestResourceStream(resourceName);
        if (stream == null)
            return $"[Document not found: {fileName}]";

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
