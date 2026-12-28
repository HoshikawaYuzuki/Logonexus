using System.Net;
using System.Net.Mail;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Logonexus.Module.Identity.Services;

public sealed class SmtpVerificationEmailSender(
    IOptions<VerificationEmailSmtpOptions> options,
    IHostEnvironment environment) : IVerificationEmailSender
{
    private readonly VerificationEmailSmtpOptions settings = options.Value;

    public bool IsConfigured
    {
        get
        {
            if (string.IsNullOrWhiteSpace(settings.Host) || settings.Host.Any(char.IsControl) ||
                settings.Port is < 1 or > 65535 || settings.TimeoutSeconds is < 1 or > 120 ||
                (!settings.EnableSsl && !environment.IsDevelopment() && !environment.IsEnvironment("Testing")) ||
                (string.IsNullOrEmpty(settings.Username) != string.IsNullOrEmpty(settings.Password))) return false;
            return MailAddress.TryCreate(settings.FromEmail, out var address) && address.Address == settings.FromEmail;
        }
    }

    public async Task SendAsync(string email, string displayName, string verificationUrl, CancellationToken cancellationToken = default)
    {
        if (!IsConfigured)
            throw new VerificationEmailDeliveryException("Verification email delivery is not configured.");
        if (!Uri.TryCreate(verificationUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new VerificationEmailDeliveryException("Verification email address is invalid.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        try
        {
            using var message = new MailMessage
            {
                From = new MailAddress(settings.FromEmail, settings.FromName, Encoding.UTF8),
                Subject = "Xác minh email / Verify your email · Logonexus",
                SubjectEncoding = Encoding.UTF8,
                BodyEncoding = Encoding.UTF8
            };
            message.To.Add(new MailAddress(email));
            var name = string.IsNullOrWhiteSpace(displayName) ? "bạn / there" : displayName;
            var text = $"Chào {name},\n\nXác minh địa chỉ email của bạn tại Logonexus bằng liên kết bên dưới. Mở trang rồi bấm Xác minh email để hoàn tất.\n\nVerify your Logonexus email address by opening this link and selecting Verify email.\n\n{verificationUrl}\n\nNếu bạn không yêu cầu, hãy bỏ qua email này. / If you did not request this email, you can ignore it.";
            message.Body = text;
            message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(text, Encoding.UTF8, "text/plain"));
            var html = $"<!doctype html><html><body><p>Chào / Hello {WebUtility.HtmlEncode(name)},</p><p>Xác minh địa chỉ email của bạn tại Logonexus. Mở trang rồi bấm <strong>Xác minh email</strong> để hoàn tất.</p><p>Verify your Logonexus email address by opening the page and selecting <strong>Verify email</strong>.</p><p><a href=\"{WebUtility.HtmlEncode(verificationUrl)}\">Xác minh email / Verify email</a></p><p>Nếu bạn không yêu cầu, hãy bỏ qua email này. / If you did not request this email, you can ignore it.</p></body></html>";
            message.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(html, Encoding.UTF8, "text/html"));
            using var client = new SmtpClient(settings.Host, settings.Port)
            {
                EnableSsl = settings.EnableSsl,
                DeliveryMethod = SmtpDeliveryMethod.Network,
                UseDefaultCredentials = false,
                Timeout = settings.TimeoutSeconds * 1000
            };
            if (!string.IsNullOrEmpty(settings.Username))
                client.Credentials = new NetworkCredential(settings.Username, settings.Password);
            await client.SendMailAsync(message, deadline.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is SmtpException or OperationCanceledException or FormatException or ArgumentException or InvalidOperationException)
        {
            // SMTP errors can contain recipient data. Never expose their details or the verification URL.
            throw new VerificationEmailDeliveryException("Verification email could not be sent. Please try again later.");
        }
    }
}
