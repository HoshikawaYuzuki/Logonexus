namespace Logonexus.Module.Identity.Services;

public interface IVerificationEmailSender
{
    bool IsConfigured { get; }
    Task SendAsync(string email, string displayName, string verificationUrl, CancellationToken cancellationToken = default);
}

public sealed class VerificationEmailDeliveryException : Exception
{
    public VerificationEmailDeliveryException(string message) : base(message) { }
}
