using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using GlamourSaver.Models;

namespace GlamourSaver.Services;

public sealed class DiscordWebhookService(
    Configuration configuration,
    LocalizationService localization) : IDisposable
{
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(30) };
    // Discord rejects webhook username overrides containing the word "discord".
    private const string WebhookUsername = "Glamour Saver";

    public static bool IsValidWebhook(string? raw)
    {
        if (!Uri.TryCreate(raw?.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return false;
        return (uri.Host.Equals("discord.com", StringComparison.OrdinalIgnoreCase)
                || uri.Host.Equals("discordapp.com", StringComparison.OrdinalIgnoreCase))
               && uri.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.OrdinalIgnoreCase);
    }

    public async Task SendAsync(CoordinateSnapshot snapshot, byte[] png, CancellationToken cancellationToken = default)
    {
        var url = configuration.DiscordWebhookUrl.Trim();
        if (!IsValidWebhook(url))
            throw new InvalidOperationException(localization.Text(
                "Configure a Discord Webhook URL first.",
                "Discord Webhook URLを設定してください。"));

        var description = BuildDescription(snapshot);
        var payload = JsonSerializer.Serialize(new
        {
            username = WebhookUsername,
            embeds = new[]
            {
                new
                {
                    title = snapshot.CharacterName,
                    description,
                    color = 0xC78BDC,
                    image = new { url = "attachment://coordinate.png" },
                    footer = new
                    {
                        text = localization.Format("Captured: {0}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")),
                    },
                },
            },
            attachments = new[] { new { id = 0, filename = "coordinate.png" } },
        });

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(payload, Encoding.UTF8, "application/json"), "payload_json");
        var image = new ByteArrayContent(png);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(image, "files[0]", "coordinate.png");

        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = form };
        using var response = await SendSafelyAsync(request, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
    }

    public async Task TestAsync(CancellationToken cancellationToken = default)
    {
        var url = configuration.DiscordWebhookUrl.Trim();
        if (!IsValidWebhook(url))
            throw new InvalidOperationException(localization.Text(
                "Configure a Discord Webhook URL first.",
                "Discord Webhook URLを設定してください。"));
        var payload = JsonSerializer.Serialize(new
        {
            content = localization.Text(
                "Glamour Saver: Webhook connection test succeeded.",
                "Glamour Saver: Webhook接続テストに成功しました。"),
            username = WebhookUsername,
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        using var response = await SendSafelyAsync(request, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
    }

    public async Task ApplyIconAsync(CancellationToken cancellationToken = default)
    {
        var url = configuration.DiscordWebhookUrl.Trim();
        if (!IsValidWebhook(url))
            throw new InvalidOperationException(localization.Text(
                "Configure a Discord Webhook URL first.",
                "Discord Webhook URLを設定してください。"));

        await using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("GlamourSaver.icon.png")
                                 ?? throw new InvalidOperationException(localization.Text(
                                     "The bundled icon could not be loaded.",
                                     "内蔵アイコンを読み込めませんでした。"));
        using var memory = new MemoryStream();
        await stream.CopyToAsync(memory, cancellationToken).ConfigureAwait(false);
        var avatar = "data:image/png;base64," + Convert.ToBase64String(memory.ToArray());
        var payload = JsonSerializer.Serialize(new { avatar });
        using var request = new HttpRequestMessage(HttpMethod.Patch, url)
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        using var response = await SendSafelyAsync(request, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
    }

    private string BuildDescription(CoordinateSnapshot snapshot)
    {
        if (snapshot.Items.Count == 0)
            return localization.Text("No equipment could be read.", "装備を取得できませんでした。");

        var slots = configuration.IncludeSlotNames;
        var rows = snapshot.Items;
        var length = rows.Count - 1; // Inter-row newlines
        for (var i = 0; i < rows.Count; i++)
        {
            var item = rows[i];
            length += item.ItemName.Length + item.DatabaseUrl.Length + 4 + (slots ? item.SlotName.Length + 6 : 0);
            foreach (var ch in item.ItemName)
                if (NeedsEscape(ch)) length++;
        }
        return string.Create(length, (rows, slots), static (destination, state) =>
        {
            var offset = 0;
            for (var i = 0; i < state.rows.Count; i++)
            {
                var item = state.rows[i];
                if (i != 0) destination[offset++] = '\n';
                if (state.slots)
                {
                    destination[offset++] = '*';
                    destination[offset++] = '*';
                    item.SlotName.CopyTo(destination[offset..]);
                    offset += item.SlotName.Length;
                    "**: ".CopyTo(destination[offset..]);
                    offset += 4;
                }
                destination[offset++] = '[';
                foreach (var ch in item.ItemName)
                {
                    if (NeedsEscape(ch)) destination[offset++] = '\\';
                    destination[offset++] = ch;
                }
                destination[offset++] = ']';
                destination[offset++] = '(';
                item.DatabaseUrl.CopyTo(destination[offset..]);
                offset += item.DatabaseUrl.Length;
                destination[offset++] = ')';
            }
        });

        static bool NeedsEscape(char ch) => ch is '\\' or '*' or '_' or '[' or ']';
    }

    private async Task<HttpResponseMessage> SendSafelyAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        try
        {
            return await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException(localization.Text(
                "The Discord connection timed out.",
                "Discordへの接続がタイムアウトしました。"));
        }
        catch (HttpRequestException)
        {
            // HttpClientの既定例外にはWebhook URLが含まれる場合があるため、秘密値を含まない例外へ置き換える。
            throw new HttpRequestException(localization.Text(
                "Communication with Discord failed.",
                "Discordとの通信に失敗しました。"));
        }
    }

    private void EnsureSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException(localization.Format("Discord returned HTTP {0}.", (int)response.StatusCode));
    }

    public void Dispose() => http.Dispose();
}
