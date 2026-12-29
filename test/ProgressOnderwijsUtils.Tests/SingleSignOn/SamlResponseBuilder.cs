using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using ProgressOnderwijsUtils.SingleSignOn;

namespace ProgressOnderwijsUtils.Tests.SingleSignOn;

/// <summary>
/// Builds SAML 2.0 responses, signed like an identity provider would, so tests can exercise <see cref="SsoProcessor.GetAttributes"/>.
/// </summary>
sealed record SamlResponseBuilder
{
    static readonly XNamespace saml = SamlNamespaces.SAML_NS;
    static readonly XNamespace samlp = SamlNamespaces.SAMLP_NS;

    public string ResponseId { get; init; } = "_response1";
    public string AssertionId { get; init; } = "_assertion1";
    public string InResponseTo { get; init; } = "_request1";
    public string Issuer { get; init; } = "https://idp.example.com/metadata";
    public string Audience { get; init; } = "https://sp.example.com/metadata";
    public string Destination { get; init; } = "https://sp.example.com/acs";
    public string StatusCode { get; init; } = "urn:oasis:names:tc:SAML:2.0:status:Success";
    public DateTime NotBefore { get; init; } = DateTime.UtcNow.AddMinutes(-5);
    public DateTime NotOnOrAfter { get; init; } = DateTime.UtcNow.AddMinutes(5);
    public string Uid { get; init; } = "jdoe";
    public string[] Emails { get; init; } = ["jdoe@example.com",];
    public string[] Roles { get; init; } = ["student",];
    public string Domain { get; init; } = "example.com";

    public static X509Certificate2 CreateCertificate(string subject = "CN=Test IdP")
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    }

    static string Utc(DateTime dateTime)
        => XmlConvert.ToString(dateTime, XmlDateTimeSerializationMode.Utc);

    static XElement Attribute(string name, IEnumerable<string> values)
        => new(saml + "Attribute", new XAttribute("Name", name), values.Select(v => new XElement(saml + "AttributeValue", v)));

    public XElement BuildAssertion()
        => new(
            saml + "Assertion",
            new XAttribute("Version", "2.0"),
            new XAttribute("ID", AssertionId),
            new XAttribute("IssueInstant", Utc(DateTime.UtcNow)),
            new XElement(saml + "Issuer", Issuer),
            new XElement(
                saml + "Subject",
                new XElement(saml + "NameID", Uid),
                new XElement(
                    saml + "SubjectConfirmation",
                    new XAttribute("Method", "urn:oasis:names:tc:SAML:2.0:cm:bearer"),
                    new XElement(
                        saml + "SubjectConfirmationData",
                        new XAttribute("NotOnOrAfter", Utc(NotOnOrAfter)),
                        new XAttribute("Recipient", Destination),
                        new XAttribute("InResponseTo", InResponseTo)
                    )
                )
            ),
            new XElement(
                saml + "Conditions",
                new XAttribute("NotBefore", Utc(NotBefore)),
                new XAttribute("NotOnOrAfter", Utc(NotOnOrAfter)),
                new XElement(saml + "AudienceRestriction", new XElement(saml + "Audience", Audience))
            ),
            new XElement(
                saml + "AuthnStatement",
                new XAttribute("AuthnInstant", Utc(DateTime.UtcNow)),
                new XElement(saml + "AuthnContext", new XElement(saml + "AuthnContextClassRef", "urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport"))
            ),
            new XElement(
                saml + "AttributeStatement",
                Attribute("urn:mace:dir:attribute-def:uid", [Uid,]),
                Attribute("urn:mace:dir:attribute-def:mail", Emails),
                Attribute("urn:mace:dir:attribute-def:eduPersonAffiliation", Roles),
                Attribute("urn:mace:terena.org:attribute-def:schacHomeOrganization", [Domain,])
            )
        );

    public XElement BuildResponse(XElement assertion)
        => new(
            samlp + "Response",
            new XAttribute(XNamespace.Xmlns + "samlp", samlp.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "saml", saml.NamespaceName),
            new XAttribute("ID", ResponseId),
            new XAttribute("Version", "2.0"),
            new XAttribute("IssueInstant", Utc(DateTime.UtcNow)),
            new XAttribute("Destination", Destination),
            new XAttribute("InResponseTo", InResponseTo),
            new XElement(saml + "Issuer", Issuer),
            new XElement(samlp + "Status", new XElement(samlp + "StatusCode", new XAttribute("Value", StatusCode))),
            assertion
        );

    /// <summary>
    /// The response as an XML document whose assertion is signed (enveloped signature, placed after the assertion's Issuer, as the schema requires).
    /// </summary>
    public XmlDocument BuildSignedDocument(X509Certificate2 signingCertificate)
    {
        var doc = new XmlDocument { PreserveWhitespace = true, };
        doc.LoadXml(BuildResponse(BuildAssertion()).ToString(SaveOptions.DisableFormatting));
        var assertion = (XmlElement)doc.GetElementsByTagName("Assertion", saml.NamespaceName)[0].AssertNotNull();
        SignElement(doc, assertion, signingCertificate);
        return doc;
    }

    public static void SignElement(XmlDocument doc, XmlElement element, X509Certificate2 signingCertificate)
    {
        var signedXml = new SignedXml(doc) { SigningKey = signingCertificate.GetRSAPrivateKey().AssertNotNull(), };
        signedXml.SignedInfo.AssertNotNull().CanonicalizationMethod = SignedXml.XmlDsigExcC14NTransformUrl;
        var reference = new Reference("#" + element.GetAttribute("ID"));
        reference.AddTransform(new XmlDsigEnvelopedSignatureTransform());
        reference.AddTransform(new XmlDsigExcC14NTransform());
        signedXml.AddReference(reference);
        var keyInfo = new KeyInfo();
        keyInfo.AddClause(new KeyInfoX509Data(signingCertificate));
        signedXml.KeyInfo = keyInfo;
        signedXml.ComputeSignature();
        var issuer = element.GetElementsByTagName("Issuer", saml.NamespaceName)[0].AssertNotNull();
        _ = element.InsertAfter(doc.ImportNode(signedXml.GetXml(), true), issuer);
    }

    public static string Encode(XmlDocument doc)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(doc.OuterXml));

    public static string Encode(XElement unsignedResponse)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(unsignedResponse.ToString(SaveOptions.DisableFormatting)));

    public string BuildSignedAndEncoded(X509Certificate2 signingCertificate)
        => Encode(BuildSignedDocument(signingCertificate));
}
