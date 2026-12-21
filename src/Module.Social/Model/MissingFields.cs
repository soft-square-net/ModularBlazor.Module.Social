namespace soft.square.net.Module.Social.Model;

/// <summary>The legal-entity fields the Connect check names, as texts for people (English keys; Arabic in i18n/ar.json).</summary>
public static class MissingFields
{
    public static string Text(string key) => key switch
    {
        "legalName" => "Legal name",
        "registrationNumber" => "Registration or licence number",
        "taxId" => "Tax id",
        "country" => "Country",
        "address" => "Address",
        "domain" => "Website domain",
        "primaryDomain" => "Primary domain",
        "responsiblePerson" => "Responsible person",
        "contactMailbox" => "Contact mailbox",
        "privacyPolicyUrl" => "Privacy policy address",
        "termsUrl" => "Terms address",
        "dataDeletionUrl" => "Data deletion address",
        _ => key
    };

    public static IReadOnlyList<string> All { get; } =
    [
        "legalName", "registrationNumber", "taxId", "country", "address", "domain", "primaryDomain", "responsiblePerson", "contactMailbox",
        "privacyPolicyUrl", "termsUrl", "dataDeletionUrl"
    ];
}
