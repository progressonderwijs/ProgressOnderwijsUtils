using System.Security.Cryptography.X509Certificates;
using ProgressOnderwijsUtils.SingleSignOn;

namespace ProgressOnderwijsUtils.Tests.SingleSignOn;

public sealed class SsoProcessorDtdTest
{
    static readonly X509Certificate2 idpCertificate = SamlResponseBuilder.CreateCertificate();

    static string SignedResponseXml()
        => new SamlResponseBuilder().BuildSignedDocument(idpCertificate).OuterXml;

    static string Encode(string xml)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(xml));

    static string ErrorOf(Maybe<SsoAttributes, string> result)
        => result.TryGet(out _, out var error) ? throw new("Expected an error, but the response was accepted") : error;

    [Fact]
    public void Signed_response_without_dtd_is_accepted()
        => _ = SsoProcessor.GetAttributes(Encode(SignedResponseXml()), idpCertificate).AssertOk();

    [Fact]
    public void Response_with_a_dtd_is_rejected()
    {
        // SAML 2.0 core (section 1.3.1) forbids DTDs in SAML messages; processing one allows entity expansion before the signature is checked.
        var error = ErrorOf(SsoProcessor.GetAttributes(Encode("<!DOCTYPE Response [<!ENTITY x \"x\">]>" + SignedResponseXml()), idpCertificate));
        PAssert.That(() => error.StartsWith("Invalid XML", StringComparison.Ordinal));
    }

    [Fact]
    public void Response_with_an_entity_expansion_bomb_is_rejected_before_expansion()
    {
        var bomb = "<!DOCTYPE Response [<!ENTITY a0 \"aaaaaaaaaa\">"
            + string.Concat(Enumerable.Range(1, 9).Select(i => $"<!ENTITY a{i} \"{string.Concat(Enumerable.Repeat($"&a{i - 1};", 10))}\">"))
            + "]>";
        var xml = bomb + SignedResponseXml().Replace("<saml:NameID>jdoe</saml:NameID>", "<saml:NameID>&a9;</saml:NameID>", StringComparison.Ordinal);
        var error = ErrorOf(SsoProcessor.GetAttributes(Encode(xml), idpCertificate));
        PAssert.That(() => error.StartsWith("Invalid XML", StringComparison.Ordinal) && error.Contains("DTD", StringComparison.Ordinal));
    }
}
