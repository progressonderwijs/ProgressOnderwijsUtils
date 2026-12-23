using System.Security.Cryptography.X509Certificates;
using ProgressOnderwijsUtils.SingleSignOn;

namespace ProgressOnderwijsUtils.Tests.SingleSignOn;

public sealed class SsoProcessorGetAttributesTest
{
    static readonly X509Certificate2 idpCertificate = SamlResponseBuilder.CreateCertificate();
    static readonly SamlResponseBuilder validResponse = new();

    static string ErrorOf(Maybe<SsoAttributes, string> result)
        => result.TryGet(out _, out var error) ? throw new($"Expected an error, but the response was accepted") : error;

    [Fact]
    public void Valid_signed_response_is_accepted()
    {
        var attributes = SsoProcessor.GetAttributes(validResponse.BuildSignedAndEncoded(idpCertificate), idpCertificate).AssertOk();

        PAssert.That(() => attributes.Uid == "jdoe");
        PAssert.That(() => attributes.Domain == "example.com");
        Assert.Equal(["jdoe@example.com",], attributes.Email);
        Assert.Equal(["student",], attributes.Roles);
        PAssert.That(() => attributes.InResponseTo == "_request1");
        PAssert.That(() => attributes.AuthnContextClassRef == "urn:oasis:names:tc:SAML:2.0:ac:classes:PasswordProtectedTransport");
    }

    [Fact]
    public void Response_that_is_not_base64_is_rejected()
        => PAssert.That(() => ErrorOf(SsoProcessor.GetAttributes("not base64!", idpCertificate)).StartsWith("Invalid base64", StringComparison.Ordinal));

    [Fact]
    public void Response_that_is_not_xml_is_rejected()
        => PAssert.That(() => ErrorOf(SsoProcessor.GetAttributes(Convert.ToBase64String(Encoding.UTF8.GetBytes("<oops")), idpCertificate)).StartsWith("Invalid XML", StringComparison.Ordinal));

    [Fact]
    public void Response_that_violates_the_schema_is_rejected()
    {
        var response = validResponse.BuildResponse(validResponse.BuildAssertion());
        response.Attribute("Version").AssertNotNull().Remove();
        PAssert.That(() => ErrorOf(SsoProcessor.GetAttributes(SamlResponseBuilder.Encode(response), idpCertificate)).StartsWith("Response invalid", StringComparison.Ordinal));
    }

    [Fact]
    public void Unsigned_response_is_rejected()
        => PAssert.That(() => ErrorOf(SsoProcessor.GetAttributes(SamlResponseBuilder.Encode(validResponse.BuildResponse(validResponse.BuildAssertion())), idpCertificate)) == "Signature missing");

    [Fact]
    public void Response_signed_by_another_key_is_rejected()
    {
        var otherCertificate = SamlResponseBuilder.CreateCertificate("CN=Attacker");
        PAssert.That(() => ErrorOf(SsoProcessor.GetAttributes(validResponse.BuildSignedAndEncoded(otherCertificate), idpCertificate)) == "Signature invalid");
    }

    [Fact]
    public void Response_modified_after_signing_is_rejected()
    {
        var doc = validResponse.BuildSignedDocument(idpCertificate);
        var uidValue = doc.GetElementsByTagName("AttributeValue", SamlNamespaces.SAML_NS.NamespaceName)[0].AssertNotNull();
        uidValue.InnerText = "admin";
        PAssert.That(() => ErrorOf(SsoProcessor.GetAttributes(SamlResponseBuilder.Encode(doc), idpCertificate)) == "Signature invalid");
    }

    [Fact]
    public void Response_with_two_signatures_is_rejected()
    {
        var doc = validResponse.BuildSignedDocument(idpCertificate);
        var response = doc.DocumentElement.AssertNotNull();
        SamlResponseBuilder.SignElement(doc, response, idpCertificate);
        PAssert.That(() => ErrorOf(SsoProcessor.GetAttributes(SamlResponseBuilder.Encode(doc), idpCertificate)) == "Multiple signatures");
    }

    [Fact]
    public void Expired_response_is_rejected()
    {
        var expired = validResponse with { NotBefore = DateTime.UtcNow.AddMinutes(-10), NotOnOrAfter = DateTime.UtcNow.AddMinutes(-1), };
        PAssert.That(() => ErrorOf(SsoProcessor.GetAttributes(expired.BuildSignedAndEncoded(idpCertificate), idpCertificate)).StartsWith("Expired", StringComparison.Ordinal));
    }

    [Fact]
    public void Response_with_unsuccessful_status_is_rejected()
    {
        var failed = validResponse with { StatusCode = "urn:oasis:names:tc:SAML:2.0:status:Requester", };
        PAssert.That(() => ErrorOf(SsoProcessor.GetAttributes(failed.BuildSignedAndEncoded(idpCertificate), idpCertificate)) == "Missing Assertion element");
    }
}
