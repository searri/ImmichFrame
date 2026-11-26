using ImmichFrame.Core.Api;
using ImmichFrame.Core.Exceptions;
using ImmichFrame.Core.Helpers;
using ImmichFrame.WebApi.Helpers;
using ImmichFrame.WebApi.Models;
using ImmichFrame.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ImmichFrame.WebApi.Controllers
{
    public class AdminStatusDto
    {
        /// <summary>What the admin UI should show.</summary>
        public AdminUiState State { get; set; } = AdminUiState.Disabled;
    }

    public class AdminSetupDto
    {
        public string AdminPassword { get; set; } = string.Empty;
    }

    public class SettingsUpdateResultDto
    {
        public List<string> Warnings { get; set; } = new();
    }

    public class AccountTestResultDto
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public string? Version { get; set; }
    }

    public class AccountAlbumDto
    {
        public Guid Id { get; set; }
        public string AlbumName { get; set; } = string.Empty;
        public long? AssetCount { get; set; }
    }

    public class AssetPreviewRequest
    {
        public ServerAccountSettings Account { get; set; } = new();
        public Guid AssetId { get; set; }
    }
    [ApiController]
    [Route("api/[controller]")]
    [Authorize(AuthenticationSchemes = ImmichFrameAdminAuthenticationHandler.SchemeName)]
    public class AdminController : ControllerBase
    {
        private readonly ILogger<AdminController> _logger;
        private readonly SettingsService _settingsService;
        private readonly AdminAuthService _adminAuthService;
        private readonly IHttpClientFactory _httpClientFactory;

        public AdminController(ILogger<AdminController> logger, SettingsService settingsService,
            AdminAuthService adminAuthService, IHttpClientFactory httpClientFactory)
        {
            _logger = logger;
            _settingsService = settingsService;
            _adminAuthService = adminAuthService;
            _httpClientFactory = httpClientFactory;
        }

        [HttpGet("Status", Name = "GetAdminStatus")]
        [AllowAnonymous]
        [AllowWhenFileManaged]
        public AdminStatusDto GetStatus()
        {
            return new AdminStatusDto { State = _adminAuthService.State };
        }

        /// <summary>
        /// Claims an unconfigured instance by setting the admin password. Anonymous on
        /// purpose: without it a fresh install has no way into the admin UI. Closes for
        /// good as soon as a password exists, from either the environment or the database.
        /// Any settings imported from a config file are preserved.
        /// </summary>
        [HttpPost("Setup", Name = "SetupAdmin")]
        [AllowAnonymous]
        [ProducesResponseType(typeof(SettingsUpdateResultDto), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
        public async Task<ActionResult<SettingsUpdateResultDto>> Setup([FromBody] AdminSetupDto setup)
        {
            if (string.IsNullOrWhiteSpace(setup.AdminPassword))
            {
                return Problem(detail: "An admin password is required.", statusCode: StatusCodes.Status400BadRequest);
            }

            SetupResult result;
            try
            {
                result = await _settingsService.TryClaimSetupAsync(
                    setup.AdminPassword, () => _adminAuthService.SetupRequired);
            }
            catch (SettingsNotValidException ex)
            {
                _logger.LogWarning("Rejected setup: {message}", ex.Message);
                return Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
            }

            if (result == SetupResult.AlreadyClaimed)
            {
                return Problem(detail: "ImmichFrame is already configured.", statusCode: StatusCodes.Status409Conflict);
            }

            _logger.LogInformation("Admin password set through onboarding.");
            return Ok(new SettingsUpdateResultDto());
        }

        /// <summary>
        /// The raw settings for editing. Secrets are included on purpose: the caller is
        /// authenticated with the dedicated admin password, and masking would break the
        /// GET-edit-PUT round-trip.
        /// </summary>
        [HttpGet("Settings", Name = "GetAdminSettings")]
        public ServerSettings GetSettings()
        {
            // Secrets in the body: keep them out of browser and proxy caches.
            Response.Headers.CacheControl = "no-store";
            return _settingsService.GetRawSettings();
        }

        [HttpPut("Settings", Name = "UpdateAdminSettings")]
        [ProducesResponseType(typeof(SettingsUpdateResultDto), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
        public async Task<ActionResult<SettingsUpdateResultDto>> UpdateSettings([FromBody] ServerSettings settings)
        {
            Core.Interfaces.IServerSettings validated;
            try
            {
                validated = await _settingsService.UpdateAsync(settings);
            }
            catch (SettingsNotValidException ex)
            {
                _logger.LogWarning("Rejected settings update: {message}", ex.Message);
                return Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
            }

            // Non-blocking checks: saving is allowed even if a server is currently unreachable
            // (e.g. pre-provisioning), but the admin should know about it.
            var checks = await Task.WhenAll(validated.Accounts
                .Select(account => ImmichServerVersionChecker.CheckAccount(account, _httpClientFactory)));

            return Ok(new SettingsUpdateResultDto
            {
                Warnings = checks.Where(c => !c.Success).Select(c => c.Message).ToList()
            });
        }

        [HttpPost("Settings/TestAccount", Name = "TestAccount")]
        public async Task<AccountTestResultDto> TestAccount([FromBody] ServerAccountSettings account)
        {
            try
            {
                account.ValidateAndInitialize(); // resolves ApiKeyFile if given
            }
            catch (Exception ex)
            {
                return new AccountTestResultDto { Success = false, Message = ex.Message };
            }

            var check = await ImmichServerVersionChecker.CheckAccount(account, _httpClientFactory);
            return new AccountTestResultDto { Success = check.Success, Message = check.Message, Version = check.Version };
        }

        [HttpPost("Settings/Albums", Name = "GetAccountAlbums")]
        [ProducesResponseType(typeof(List<AccountAlbumDto>), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
        public async Task<ActionResult<List<AccountAlbumDto>>> GetAccountAlbums([FromBody] ServerAccountSettings account)
        {
            try
            {
                account.ValidateAndInitialize();
            }
            catch (Exception ex)
            {
                return Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
            }

            if (string.IsNullOrWhiteSpace(account.ImmichServerUrl))
            {
                return Problem(detail: "Immich server URL is required.", statusCode: StatusCodes.Status400BadRequest);
            }

            try
            {
                var httpClient = _httpClientFactory.CreateClient(ImmichApiHttpClientExtensions.ImmichApiAccountClient);
                httpClient.UseApiKey(account.ApiKey);
                var immichApi = new ImmichApi(account.ImmichServerUrl, httpClient);

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                var albums = await immichApi.GetAllAlbumsAsync(null, null, null, null, null, cts.Token);

                var result = albums
                    .Select(a => new AccountAlbumDto
                    {
                        Id = a.Id,
                        AlbumName = string.IsNullOrWhiteSpace(a.AlbumName) ? "Untitled Album" : a.AlbumName,
                        AssetCount = a.AssetCount
                    })
                    .OrderBy(a => a.AlbumName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return Ok(result);
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Failed to fetch albums for account {url}: {message}", account.ImmichServerUrl, ex.Message);
                return Problem(detail: $"Could not load albums from Immich: {ex.Message}", statusCode: StatusCodes.Status502BadGateway);
            }
        }

        [HttpPost("Settings/AssetPreview", Name = "PreviewAsset")]
        [Produces("image/jpeg", "image/webp", "application/octet-stream", "application/problem+json")]
        [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
        [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status502BadGateway)]
        public async Task<IActionResult> PreviewAsset(
            [FromBody] AssetPreviewRequest request,
            CancellationToken cancellationToken = default)
        {
            try
            {
                request.Account.ValidateAndInitialize();
            }
            catch (Exception ex)
            {
                return Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest);
            }

            if (string.IsNullOrWhiteSpace(request.Account.ImmichServerUrl))
            {
                return Problem(detail: "Immich server URL is required.", statusCode: StatusCodes.Status400BadRequest);
            }

            if (request.Account.ExcludedAssets?.Contains(request.AssetId) != true)
            {
                return Problem(
                    detail: "Asset ID must be in the account blocklist.",
                    statusCode: StatusCodes.Status400BadRequest);
            }

            try
            {
                var httpClient = _httpClientFactory.CreateClient(ImmichApiHttpClientExtensions.ImmichApiAccountClient);
                httpClient.UseApiKey(request.Account.ApiKey);
                var immichApi = new ImmichApi(request.Account.ImmichServerUrl, httpClient);

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var preview = await immichApi.ViewAssetAsync(
                    true, request.AssetId, string.Empty, AssetMediaSize.Preview, null, timeout.Token);

                if (preview == null)
                {
                    return NotFound();
                }

                var contentType = preview.Headers.TryGetValue("Content-Type", out var contentTypes)
                    ? contentTypes.FirstOrDefault()
                    : null;
                HttpContext.Response.RegisterForDispose(preview);
                Response.Headers.CacheControl = "no-store";
                return File(preview.Stream, contentType ?? "application/octet-stream");
            }
            catch (ApiException ex) when (ex.StatusCode == StatusCodes.Status404NotFound)
            {
                return NotFound();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    "Failed to fetch asset preview for account {url}: {message}",
                    request.Account.ImmichServerUrl,
                    ex.Message);
                return Problem(
                    detail: "Could not load image preview from Immich.",
                    statusCode: StatusCodes.Status502BadGateway);
            }
        }
    }
}
