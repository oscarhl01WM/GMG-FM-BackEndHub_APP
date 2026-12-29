using System.Text.Json;
using Hub.Business.Students;
using Hub.Models.Students;
using System.Net;

namespace Hub.Api.Students;

/// <summary>Resuelve la cuenta autenticada a un owner de HubSpot; nunca expone IDs al cliente web.</summary>
public sealed class HubSpotOwnerLookupClient(HttpClient client, Func<TimeSpan, CancellationToken, Task>? delay = null)
    : IStudentOwnerLookup, IStudentCrmOwnerReader
{
    private readonly Func<TimeSpan, CancellationToken, Task> delay = delay ?? Task.Delay;

    public async Task<StudentCrmOwnerLookupResult> FindCacheOwnerByEmailAsync(string email, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        try
        {
            StudentCrmOwnerProjection? match = null;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var cursors = new HashSet<string>(StringComparer.Ordinal);
            string? after = null;
            for (var page = 0; page < 20; page++)
            {
                var path = $"/crm/v3/owners?email={Uri.EscapeDataString(email.Trim())}&limit=100" +
                    (after is null ? "" : $"&after={Uri.EscapeDataString(after)}");
                using var response = await GetWithRetryAsync(path, cancellationToken);
                if (!response.IsSuccessStatusCode) throw HttpFailure(response);
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                    throw InvalidResponse();
                foreach (var item in results.EnumerateArray())
                {
                    var owner = ParseOwner(item);
                    if (!ids.Add(owner.Id) || string.IsNullOrWhiteSpace(owner.Email) ||
                        !string.Equals(owner.Email.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase)) throw InvalidResponse();
                    if (match is not null) return new(OwnerLookupOutcome.Ambiguous, null);
                    match = owner;
                }
                if (!root.TryGetProperty("paging", out var paging) || paging.ValueKind == JsonValueKind.Null)
                    return match is null ? new(OwnerLookupOutcome.NotFound, null) : new(OwnerLookupOutcome.Found, match);
                if (paging.ValueKind != JsonValueKind.Object) throw InvalidResponse();
                if (!paging.TryGetProperty("next", out var next))
                    return match is null ? new(OwnerLookupOutcome.NotFound, null) : new(OwnerLookupOutcome.Found, match);
                after = ReadRequiredString(next, "after");
                if (after.Length > 2048 || !cursors.Add(after)) throw InvalidResponse();
            }
            throw InvalidResponse();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (JsonException) { throw InvalidResponse(); }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException) { throw Unavailable(); }
    }

    public async Task<StudentCrmOwnerProjection?> FindCacheOwnerByIdAsync(string ownerId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        if (ownerId is "." or ".." || ownerId.Any(char.IsControl)) throw InvalidResponse();
        try
        {
            using var response = await GetWithRetryAsync($"/crm/v3/owners/{Uri.EscapeDataString(ownerId)}", cancellationToken);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (!response.IsSuccessStatusCode) throw HttpFailure(response);
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var owner = ParseOwner(document.RootElement);
            if (!string.Equals(owner.Id, ownerId, StringComparison.Ordinal)) throw InvalidResponse();
            return owner;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (JsonException) { throw InvalidResponse(); }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException) { throw Unavailable(); }
    }

    private static StudentCrmOwnerProjection ParseOwner(JsonElement owner)
    {
        var id = ReadRequiredString(owner, "id");
        var email = ReadOptionalString(owner, "email");
        var name = string.Join(" ", new[] { ReadOptionalString(owner, "firstName")?.Trim(), ReadOptionalString(owner, "lastName")?.Trim() }
            .Where(part => !string.IsNullOrWhiteSpace(part)));
        bool? active = null;
        if (owner.TryGetProperty("archived", out var archived))
        {
            if (archived.ValueKind == JsonValueKind.True) active = false;
            else if (archived.ValueKind == JsonValueKind.False && owner.TryGetProperty("userId", out var userId) &&
                (userId.ValueKind == JsonValueKind.Number || (userId.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(userId.GetString())))) active = true;
            else if (archived.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) throw InvalidResponse();
        }
        return new(id, string.IsNullOrEmpty(name) ? null : name, email, active);
    }

    private async Task<HttpResponseMessage> GetWithRetryAsync(string path, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var response = await client.GetAsync(path, cancellationToken);
            if ((response.StatusCode != HttpStatusCode.TooManyRequests && (int)response.StatusCode < 500) || attempt >= 3) return response;
            var retryAfter = response.Headers.RetryAfter?.Delta ??
                (response.Headers.RetryAfter?.Date is { } date ? date - DateTimeOffset.UtcNow : TimeSpan.FromMilliseconds(250 * attempt));
            if (retryAfter > TimeSpan.FromSeconds(30)) return response;
            response.Dispose();
            await delay(retryAfter < TimeSpan.Zero ? TimeSpan.Zero : retryAfter, cancellationToken);
        }
    }
    public async Task<StudentOwner?> FindByEmailAsync(string email, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);

        try
        {
            using var response = await client.GetAsync(
                $"/crm/v3/owners?email={Uri.EscapeDataString(email.Trim())}", cancellationToken);
            if (!response.IsSuccessStatusCode) throw Unavailable();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("results", out var results)
                || results.ValueKind != JsonValueKind.Array)
                throw Unavailable();

            if (results.GetArrayLength() == 0) return null;
            if (results.GetArrayLength() != 1) throw Unavailable();

            var owner = results[0];
            var id = ReadRequiredString(owner, "id");
            var ownerEmail = ReadRequiredString(owner, "email");
            if (!string.Equals(ownerEmail, email.Trim(), StringComparison.OrdinalIgnoreCase)) throw Unavailable();

            var firstName = ReadOptionalString(owner, "firstName")?.Trim();
            var lastName = ReadOptionalString(owner, "lastName")?.Trim();
            var name = string.Join(" ", new[] { firstName, lastName }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
            return new StudentOwner(id, string.IsNullOrEmpty(name) ? null : name, ownerEmail);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
        {
            throw Unavailable();
        }
    }

    private static string ReadRequiredString(JsonElement root, string name)
    {
        var value = ReadOptionalString(root, name);
        return string.IsNullOrWhiteSpace(value) ? throw InvalidResponse() : value;
    }

    private static string? ReadOptionalString(JsonElement root, string name)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var value)
            || value.ValueKind == JsonValueKind.Null)
            return null;
        if (value.ValueKind != JsonValueKind.String) throw InvalidResponse();
        return value.GetString();
    }

    private static InvalidOperationException Unavailable() => StudentCrmFailure.Create("unavailable");
    private static InvalidOperationException InvalidResponse() => StudentCrmFailure.Create("invalid_response");
    private static InvalidOperationException HttpFailure(HttpResponseMessage response) => StudentCrmFailure.Create(
        response.StatusCode == HttpStatusCode.TooManyRequests ? "rate_limited" :
        (int)response.StatusCode >= 500 || response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
            ? "unavailable" : "invalid_response");
}
