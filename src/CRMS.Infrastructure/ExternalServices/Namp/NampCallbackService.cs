using System.Text;
using System.Text.Json;
using CRMS.Application.Servicing;
using CRMS.Domain.Aggregates.Servicing;
using CRMS.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace CRMS.Infrastructure.ExternalServices.Namp;

public class NampCallbackService : INampCallbackService
{
    /// <summary>
    /// The waits between tries of a NAMP partner update that failed (CRMS-LR-003 BK-23), used only while the
    /// FacilityBookingEvents switch is on. The same update (same status, same application) is sent again; the
    /// partner treats a repeat as the same update.
    /// </summary>
    public static readonly TimeSpan[] DefaultRetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10)];
    private readonly TimeSpan[] _retryDelays;

    private readonly HttpClient _httpClient;
    private readonly NampSettings _settings;
    private readonly ILogger<NampCallbackService> _logger;
    private readonly IFinancialSwitches? _switches;

    public NampCallbackService(
        HttpClient httpClient,
        IOptions<NampSettings> settings,
        ILogger<NampCallbackService> logger,
        IFinancialSwitches? switches = null,
        TimeSpan[]? retryDelays = null)
    {
        _httpClient = httpClient;
        _settings = settings.Value;
        _logger = logger;
        _switches = switches;
        _retryDelays = retryDelays ?? DefaultRetryDelays;
    }

    public async Task SendCallbackAsync(
        string applicationReference,
        NampCallbackStatus status,
        string? note = null,
        CancellationToken ct = default)
    {
        var payload = new
        {
            applicationReference,
            status = status.ToString(),
            note,
            timestamp = DateTime.UtcNow,
        };
        var json = JsonSerializer.Serialize(payload);

        // Off, the update is sent once, as before. On, a failed update is tried again a bounded number of times.
        var retry = false;
        try
        {
            retry = _switches is not null && await _switches.IsOnAsync(FinancialSwitchNames.FacilityBookingEvents, "NAMP", null, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "NAMP callback for {Reference}: the retry switch could not be read; sending once.", applicationReference);
        }

        var tries = retry ? _retryDelays.Length + 1 : 1;
        for (var attempt = 1; attempt <= tries; attempt++)
        {
            if (await SendOnceAsync(applicationReference, status, json, attempt, ct))
                return;
            if (attempt < tries)
                await Task.Delay(_retryDelays[attempt - 1], ct);
        }
        if (retry)
            _logger.LogError("NAMP callback for {Reference} with status {Status} failed after {Tries} tries; it needs resending by hand.",
                applicationReference, status, tries);
    }

    private async Task<bool> SendOnceAsync(string applicationReference, NampCallbackStatus status, string json, int attempt, CancellationToken ct)
    {
        try
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            var response = await _httpClient.PostAsync(_settings.CallbackUrl, content, ct);
            if (response.IsSuccessStatusCode)
                return true;
            _logger.LogWarning(
                "NAMP callback for {Reference} returned {StatusCode} (try {Attempt})",
                applicationReference,
                response.StatusCode,
                attempt);
            return false;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Failed to send NAMP callback for {Reference} with status {Status} (try {Attempt})",
                applicationReference,
                status,
                attempt);
            return false;
        }
    }
}
