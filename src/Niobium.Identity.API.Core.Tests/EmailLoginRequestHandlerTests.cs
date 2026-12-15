using FluentAssertions;
using Moq;

namespace Niobium.Identity.API.Core.Tests
{
    [TestClass]
    public class EmailLoginRequestHandlerTests
    {
        private readonly EmailLoginRequestHandler subject = new(new Mock<IEmailRegistration>(MockBehavior.Strict).Object);

        [DataRow(AuthenticationScheme.BearerLoginScheme, "anything", "anything")]
        [DataRow(AuthenticationScheme.OAuthLoginScheme, "anything", "anything")]
        [DataRow("AnythingOtherThanBasic", "anything", "anything")]
        [DataRow(AuthenticationScheme.BasicLoginScheme, "", "anything")]
        [DataRow(AuthenticationScheme.BasicLoginScheme, "AnythingMissingSpliter", "anything")]
        [DataRow(AuthenticationScheme.BasicLoginScheme, "NonGuidWithSpliter|xxx", "anything")]
        [DataRow(AuthenticationScheme.BasicLoginScheme, "95B52E52-DC79-4AC0-A53F-1ACB10238494|MoreThan1Spliter|xxx", "anything")]
        [DataRow(AuthenticationScheme.BasicLoginScheme, "95B52E52-DC79-4AC0-A53F-1ACB10238494|", "anything")]
        [DataRow(AuthenticationScheme.BasicLoginScheme, "|validUserName@gmail.com", "anything")]
        [DataRow(AuthenticationScheme.BasicLoginScheme, "95B52E52-DC79-4AC0-A53F-1ACB10238494|validUserName@gmail.com", "|123456")]
        [DataRow(AuthenticationScheme.BasicLoginScheme, "95B52E52-DC79-4AC0-A53F-1ACB10238494|validUserName@gmail.com", "AnythingMissingSpliter")]
        [DataRow(AuthenticationScheme.BasicLoginScheme, "95B52E52-DC79-4AC0-A53F-1ACB10238494|validUserName@gmail.com", "TOTP|MoreThan1Spliter|xxx")]
        [DataRow(AuthenticationScheme.BasicLoginScheme, "95B52E52-DC79-4AC0-A53F-1ACB10238494|validUserName@gmail.com", "TOTP|")]
        [DataRow(AuthenticationScheme.BasicLoginScheme, "95B52E52-DC79-4AC0-A53F-1ACB10238494|validUserName@gmail.com", "TOTP|AnythingOtherThan6Digits")]
        [DataRow(AuthenticationScheme.BasicLoginScheme, "95B52E52-DC79-4AC0-A53F-1ACB10238494|validUserName@gmail.com", "AnythingOtherThanTOTP|123456")]
        [DataRow(AuthenticationScheme.BasicLoginScheme, "95B52E52-DC79-4AC0-A53F-1ACB10238494|invalidUserName", "TOTP|123456")]
        [TestMethod]
        public async Task HandleAsync_BadRequest_ThrowsException(string scheme, string identity, string? credential)
        {
            // Act
            Func<Task<LoginResult>> act = async () => await this.subject.HandleAsync(scheme, identity, credential, "192.168.123.123");

            // Assert
            await act.Should().ThrowAsync<ApplicationException>().Where(e => e.ErrorCode == Niobium.InternalError.BadRequest);
        }

        [TestMethod]
        public async Task Email_credential_must_redeem_once_before_the_standard_token_flow()
        {
            Guid app = Guid.NewGuid(), id = Guid.NewGuid(), user = Guid.NewGuid();
            const string email = "person@example.invalid";
            string name = $"{app:D}|{email}";
            string credential = $"EMAIL:{id:N}:01234567";
            Mock<IEmailRegistration> registrations = new(MockBehavior.Strict);
            registrations.SetupSequence(r => r.VerifyAsync(app, email, id, "01234567", It.IsAny<CancellationToken>()))
                .ReturnsAsync(user).ReturnsAsync((Guid?)null);
            EmailLoginRequestHandler handler = new(registrations.Object);
            foreach (string malformed in new[] { "", "PIN:test", "TOTP|123456", credential[..^1], credential + "0",
                $"EMAIL:{Guid.Empty:N}:01234567", $"EMAIL:{id:N}:0123456X" })
                Assert.IsFalse(handler.CanHandle("Basic", name, malformed));

            LoginResult result = await handler.HandleAsync("Basic", name, credential, null);
            Assert.AreEqual(user, result.User);
            Assert.AreEqual(app, result.App);
            Assert.IsNull(result.Challenge);
            await Assert.ThrowsAsync<ApplicationException>(() => handler.HandleAsync("Basic", name, credential, null));
        }
    }
}
