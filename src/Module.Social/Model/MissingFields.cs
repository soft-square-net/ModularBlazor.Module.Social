namespace soft.square.net.Module.Social.Model;

/// <summary>The legal-entity fields the Connect check names, as texts for people (English keys; Arabic in i18n/ar.json).</summary>
public static class MissingFields
{
    public static string Text(string key) => key switch
    {
        "LegalName" => "Legal name",
        "DisplayName" => "Display name",
        "RegistrationNumber" => "Registration or licence number",
        "CountryCode" => "Country",
        "Address" => "Address",
        "Domains" => "Website domain",
        "ResponsiblePerson" => "Responsible person",
        "ContactEmail" => "Contact mailbox",
        "PrivacyPolicyUrl" => "Privacy policy address",
        "TermsUrl" => "Terms address",
        "DataDeletionUrl" => "Data deletion address",
        "Signer" => "Signer of the platform apps",
        "Organization" => "The organization's legal entity (Organization could not be read)",
        _ => key
    };

    public static IReadOnlyList<string> All { get; } =
    [
        "LegalName", "DisplayName", "RegistrationNumber", "CountryCode", "Address", "Domains", "ResponsiblePerson", "ContactEmail",
        "PrivacyPolicyUrl", "TermsUrl", "DataDeletionUrl", "Signer", "Organization"
    ];
}
