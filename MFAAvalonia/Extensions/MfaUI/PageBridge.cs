using System;
using System.Text.Json;
using System.Threading.Tasks;
using MFAAvalonia.Helper;

namespace MFAAvalonia.Extensions.MfaUI;

// One bridge per local document, never shared with remote pages or subsequent navigations.
internal sealed class PageBridge(ExtensionPage page, Func<bool> active, Func<string, string?, Task<object>> execute)
{
    public string Token { get; } = Guid.NewGuid().ToString("N");
    private bool _busy;

    public async Task<string?> ReceiveAsync(string? body, Action<Action>? afterReply = null)
    {
        if (body is not { Length: > 0 and <= 8192 }) return null;
        try
        {
            using var request = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4 });
            var message = request.RootElement;
            if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("token", out var token)
                || token.GetString() != Token) return null;
            int id = message.GetProperty("id").GetInt32();
            var method = message.GetProperty("method").GetString() ?? "";
            object? result = null;
            string? error = null;
            if (!active()) error = "inactive_page";
            else if (!page.Allows(method)) error = "permission_denied";
            else if (_busy) error = "busy";
            else
            {
                _busy = true;
                try
                {
                    var name = message.TryGetProperty("name", out var value) ? value.GetString() : null;
                    result = await execute(method, name);
                    // A tab switch can destroy the calling WebView. Acknowledge it before navigating.
                    if (result is Action navigate)
                    {
                        afterReply?.Invoke(navigate);
                        result = afterReply != null;
                    }
                }
                catch (PageError ex) { error = ex.Message; }
                catch (JsonException) { error = "invalid_arguments"; }
                catch (Exception ex)
                {
                    LoggerHelper.Warning($"MFA Pages {page.Name} {method}: {ex.Message}");
                    error = "operation_failed";
                }
                finally { _busy = false; }
            }
            if (!active()) { result = null; error = "inactive_page"; }
            return JsonSerializer.Serialize(new { id, result, error, document = Token[..12] });
        }
        catch (Exception ex)
        {
            LoggerHelper.Warning($"MFA Pages {page.Name}: {ex.Message}");
            return null;
        }
    }
}

internal sealed class PageError(string code) : Exception(code);
