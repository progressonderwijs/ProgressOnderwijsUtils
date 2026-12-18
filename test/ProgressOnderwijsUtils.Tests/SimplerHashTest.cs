namespace ProgressOnderwijsUtils.Tests;

public sealed class SimplerHashTest
{
    [Fact]
    public void BasicChecks()
    {
        const string strA = @" ASDF#VA#Q$T*B#$%(DFB	<script>";
        PAssert.That(
            () =>
                SimplerHash.MD5ComputeHash(strA) != strA && SimplerHash.MD5VerifyHash(strA, SimplerHash.MD5ComputeHash(strA))
                && !SimplerHash.MD5VerifyHash(strA.Substring(1), SimplerHash.MD5ComputeHash(strA))
        );
    }

    [Fact]
    public void MD5ComputeHash_returns_lowercase_hex_digest()
        => Assert.Equal("900150983cd24fb0d6963f7d28e17f72", SimplerHash.MD5ComputeHash("abc"));

    [Fact]
    public void MD5VerifyHash_rejects_other_case_and_other_lengths()
    {
        Assert.False(SimplerHash.MD5VerifyHash("abc", "900150983CD24FB0D6963F7D28E17F72"));
        Assert.False(SimplerHash.MD5VerifyHash("abc", "900150983cd24fb0d6963f7d28e17f7"));
        Assert.False(SimplerHash.MD5VerifyHash("abc", ""));
    }
}
