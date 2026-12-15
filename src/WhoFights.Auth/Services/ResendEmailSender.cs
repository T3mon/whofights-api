using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using WhoFights.Auth.Options;

namespace WhoFights.Auth.Services;

public class ResendEmailSender(HttpClient httpClient, IOptions<ResendOptions> options) : IEmailSender
{
    private readonly string _from = $"{options.Value.FromName} <{options.Value.FromAddress}>";

    public async Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct)
    {
        using var response = await httpClient.PostAsJsonAsync(
            "emails",
            new ResendEmailRequest(_from, [toEmail], subject, htmlBody),
            ct);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            throw new InvalidOperationException($"Resend returned {(int)response.StatusCode}: {body}");
        }
    }

    private sealed record ResendEmailRequest(
        [property: JsonPropertyName("from")] string From,
        [property: JsonPropertyName("to")] string[] To,
        [property: JsonPropertyName("subject")] string Subject,
        [property: JsonPropertyName("html")] string Html);
}
