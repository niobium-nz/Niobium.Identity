using System.Text.Json;

namespace Niobium.Identity.API.Core.Tests;

[TestClass]
public sealed class InteractiveLoginRequestShapeTests
{
    private const string Email = """{"loginKind":"email","identity":"example@example.invalid"}""";
    private const string EmailVerification = """{"loginKind":"email","identity":"example@example.invalid","credential":"001234"}""";
    private const string Username = """{"loginKind":"username","identity":"fictional-account","credential":" invented password :字 "}""";
    private const string Authenticator = """{"loginKind":"authenticator","credential":"000123"}""";

    private static string Body(params string[] entries) => "{\"logins\":[" + string.Join(",", entries) + "]}";

    private static void Accept(string body, InteractiveLoginRequestShape expected)
    {
        using JsonDocument document = JsonDocument.Parse(body);
        Assert.IsTrue(InteractiveLoginRequestShapeValidator.TryClassify(document.RootElement, out var actual));
        Assert.AreEqual(expected, actual);
    }

    private static void Refuse(string body)
    {
        using JsonDocument document = JsonDocument.Parse(body);
        Assert.IsFalse(InteractiveLoginRequestShapeValidator.TryClassify(document.RootElement, out var shape));
        Assert.AreEqual(InteractiveLoginRequestShape.Unknown, shape);
    }

    [TestMethod]
    public void CanonicalFourShapesAndEitherPairOrder()
    {
        Accept(Body(Email), InteractiveLoginRequestShape.EmailDelivery);
        Accept(Body(EmailVerification), InteractiveLoginRequestShape.EmailVerification);
        Accept(Body(Username), InteractiveLoginRequestShape.UsernamePassword);
        Accept(Body(Username, Authenticator), InteractiveLoginRequestShape.UsernameWithAuthenticator);
        Accept(Body(Authenticator, Username), InteractiveLoginRequestShape.UsernameWithAuthenticator);
        Accept(Body("""{"credential":"001234","identity":"example@example.invalid","loginKind":"email"}"""),
            InteractiveLoginRequestShape.EmailVerification);
        // JSON escapes do not create a second spelling of a decoded name.
        Accept("""{"l\u006fgins":[{"loginKind":"e\u006dail","identity":"example@example.invalid"}]}""", InteractiveLoginRequestShape.EmailDelivery);
    }

    [TestMethod]
    public void ExactWireNamesAndLiteralsNoAliasesOrCallerSelectedState()
    {
        foreach (string body in new[]
        {
            """{"Logins":[]}""",
            """{"logins":[],"logins":[]}""",
            """{"logins":[],"appId":"fictional"}""",
            """{"logins":[],"credentials":"fictional"}""",
            """{"loginKind":"email","identity":"example@example.invalid"}""",
            Body("""{"loginKind":"Email","identity":"example@example.invalid"}"""),
            Body("""{"LoginKind":"email","identity":"example@example.invalid"}"""),
            Body("""{"loginKind":"email","Identity":"example@example.invalid"}"""),
            Body("""{"loginKind":"email","identity":"example@example.invalid","Credential":"001234"}"""),
            Body("""{"loginKind":"email","identity":"example@example.invalid","appId":"fictional"}"""),
            Body("""{"loginKind":"email","identity":"example@example.invalid","operationId":"fictional"}"""),
            Body("""{"loginKind":"email","identity":"example@example.invalid","challengeId":"fictional"}"""),
            Body("""{"loginKind":"email","identity":"example@example.invalid","credentials":"001234"}"""),
            Body("""{"loginKind":"sms","identity":"fictional"}"""),
            Body("""{"loginKind":60,"identity":"example@example.invalid"}"""),
        })
        {
            Refuse(body);
        }
    }

    [TestMethod]
    public void RepeatedDecodedKeysRefusedBeforeCompleteShape()
    {
        Refuse("""{"logins":[{"loginKind":"email","identity":"example@example.invalid"}],"logins":[]}""");
        Refuse("""{"logins":[{"loginKind":"email","identity":"example@example.invalid"}],"l\u006fgins":[]}""");
        Refuse(Body("""{"loginKind":"email","loginKind":"email","identity":"example@example.invalid"}"""));
        Refuse(Body("""{"loginKind":"email","identity":"example@example.invalid","identity":"another@example.invalid"}"""));
        Refuse(Body("""{"loginKind":"email","identity":"example@example.invalid","credential":"001234","credential":"001234"}"""));
        Refuse(Body("""{"loginKind":"email","identity":"example@example.invalid","credent\u0069al":"001234","credential":"001234"}"""));
    }

    [TestMethod]
    public void OmissionIsNotNullBlankNumericOrMalformedProof()
    {
        foreach (string entry in new[]
        {
            """{"loginKind":"email","identity":"example@example.invalid","credential":null}""",
            """{"loginKind":"email","identity":"example@example.invalid","credential":""}""",
            """{"loginKind":"email","identity":"example@example.invalid","credential":" "}""",
            """{"loginKind":"email","identity":"example@example.invalid","credential":123456}""",
            """{"loginKind":"email","identity":"example@example.invalid","credential":"12345"}""",
            """{"loginKind":"email","identity":"example@example.invalid","credential":"1234567"}""",
            """{"loginKind":"email","identity":"example@example.invalid","credential":"12345X"}""",
            """{"loginKind":"email","identity":"example@example.invalid","credential":"１２３４５６"}""",
            """{"loginKind":"email","identity":"example@example.invalid","credential":"٠١٢٣٤٥"}""",
            """{"loginKind":"email","identity":"example@example.invalid","credential":"001234 "}""",
            """{"loginKind":"email"}""",
            """{"loginKind":"email","identity":null}""",
            """{"loginKind":"email","identity":" "}""",
            """{"loginKind":"username","identity":"fictional-account"}""",
            """{"loginKind":"username","identity":"fictional-account","credential":null}""",
            """{"loginKind":"username","identity":"fictional-account","credential":" "}""",
            """{"loginKind":"authenticator","credential":"00012X"}""",
            """{"loginKind":"authenticator","credential":123456}""",
        })
        {
            Refuse(Body(entry));
        }
        Refuse(Body(Username, """{"loginKind":"authenticator","credential":"00012X"}"""));
        Refuse(Body(Username, """{"loginKind":"authenticator","credential":"000123","identity":null}"""));
        Refuse(Body(Username, """{"loginKind":"authenticator","credential":"000123","identity":"fictional"}"""));
        Refuse(Body(Username, """{"loginKind":"authenticator","credential":"000123","userId":"fictional"}"""));
    }

    [TestMethod]
    public void CompleteArrayRequiredNoPartialOrCompetingShape()
    {
        foreach (string body in new[]
        {
            "null", "[]", "{}", """{"logins":null}""", """{"logins":{}}""", Body(),
            Body("null"), Body("[]"), Body(Authenticator), Body(Email, EmailVerification),
            Body(Email, Username), Body(Username, Email), Body(Email, Authenticator),
            Body(Authenticator, EmailVerification), Body(Username, Username),
            Body(Authenticator, Authenticator), Body(Username, Authenticator, Email),
            Body(Email, """{"loginKind":"unknown","identity":"fictional"}"""),
            Body(Email, "null"),
        })
        {
            Refuse(body);
        }
        Assert.IsFalse(InteractiveLoginRequestShapeValidator.TryClassify(default, out var shape));
        Assert.AreEqual(InteractiveLoginRequestShape.Unknown, shape);
    }

    [TestMethod]
    public void ParseableInvalidUnicodeRefusesWithoutExposingInput()
    {
        // .NET JSON accepts these syntactic objects but throws on delayed
        // decoding of the invalid escaped surrogate in names or values.
        Refuse("""{"logins":[{"loginKind":"email","identity":"\uD800"}]}""");
        Refuse("""{"logins":[{"loginKind":"username","identity":"fictional","credential":"\uD800"}]}""");
        Refuse("""{"logins":[{"loginKind":"\uD800","identity":"fictional"}]}""");
        Refuse("""{"logins":[{"loginKind":"email","identity":"fictional","\uD800":""}]}""");
        Refuse("""{"\uD800":[]}""");
        Refuse("""{"logins":[{"loginKind":"email","identity":"fictional","credential":"\uDC00"}]}""");
    }

    [TestMethod]
    public void ShapeDoesNotChangeExactSuppliedStringsOrInterpretTheirMeaning()
    {
        // An email-like username is still a username, and nonblank password
        // whitespace and Unicode remain part of the original parsed input.
        using JsonDocument document = JsonDocument.Parse(Body(
            """{"loginKind":"username","identity":"fictional@example.invalid","credential":" invented :字 "}"""));
        string original = document.RootElement.GetRawText();
        Assert.IsTrue(InteractiveLoginRequestShapeValidator.TryClassify(document.RootElement, out var shape));
        Assert.AreEqual(InteractiveLoginRequestShape.UsernamePassword, shape);
        Assert.AreEqual(original, document.RootElement.GetRawText());
        Assert.AreEqual(" invented :字 ", document.RootElement.GetProperty("logins")[0].GetProperty("credential").GetString());

        // The classification is structural only; mailbox validity and actual
        // proof/policy decisions remain with the owning future request handler.
        Accept(Body("""{"loginKind":"email","identity":"fictional-not-a-mailbox"}"""),
            InteractiveLoginRequestShape.EmailDelivery);
    }
}
