using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Extensions;
using Jellyfin.Plugin.MediathekViewDL.Api.Models;
using Jellyfin.Plugin.MediathekViewDL.Api.Models.Enums;
using Jellyfin.Plugin.MediathekViewDL.Configuration;
using Jellyfin.Plugin.MediathekViewDL.Data;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions;
using Jellyfin.Plugin.MediathekViewDL.Services.Subscriptions.Runs;
using MediaBrowser.Common.Api;
using MediathekView.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.MediathekViewDL.Api.Controller;

/// <summary>
/// The Controller to manage the Subscriptions.
/// </summary>
[ApiController]
[Route("MediathekViewDL/[controller]")]
[Authorize(Policy = Policies.RequiresElevation)]
public class SubscriptionsController : ControllerBase
{
    private readonly IConfigurationProvider _configurationProvider;
    private readonly IDownloadHistoryRepository _downloadHistoryRepository;
    private readonly ISubscriptionProcessor _subscriptionProcessor;
    private readonly ISubscriptionRunner _subscriptionRunner;
    private readonly ISubscriptionRunRepository _runRepository;

    /// <summary>
    /// Initializes a new instance of the <see cref="SubscriptionsController"/> class.
    /// </summary>
    /// <param name="configurationProvider">The subscription service.</param>
    /// <param name="downloadHistoryRepository">The download history repository.</param>
    /// <param name="subscriptionProcessor">Tests the subscriptions.</param>
    /// <param name="subscriptionRunner">Runs the subscriptions.</param>
    /// <param name="runRepository">Has the runs that have ended.</param>
    public SubscriptionsController(IConfigurationProvider configurationProvider, IDownloadHistoryRepository downloadHistoryRepository, ISubscriptionProcessor subscriptionProcessor, ISubscriptionRunner subscriptionRunner, ISubscriptionRunRepository runRepository)
    {
        _configurationProvider = configurationProvider;
        _downloadHistoryRepository = downloadHistoryRepository;
        _subscriptionProcessor = subscriptionProcessor;
        _subscriptionRunner = subscriptionRunner;
        _runRepository = runRepository;
    }

    /// <summary>
    /// Gets all subscriptions.
    /// </summary>
    /// <returns>All subscriptions.</returns>
    [HttpGet]
    public ActionResult<List<Subscription>> GetSubscriptions()
    {
        var subscriptions = _configurationProvider.Configuration.Subscriptions;
        return Ok(subscriptions);
    }

    /// <summary>
    /// Gets a subscription by its ID.
    /// </summary>
    /// <param name="id">The ID of the Subscription.</param>
    /// <returns>The Subscription.</returns>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(Subscription), 200)]
    [ProducesResponseType(404)]
    public ActionResult<Subscription> GetSubscription(Guid id)
    {
        var subscription = _configurationProvider.Configuration.Subscriptions.FirstOrDefault(s => s.Id == id);
        if (subscription == null)
        {
            return NotFound("Subscription not found");
        }

        return Ok(subscription);
    }

    /// <summary>
    /// Creates a new subscription.
    /// </summary>
    /// <param name="subscription">The Subscription to create.</param>
    /// <returns>The created Subscription.</returns>
    [HttpPost]
    [ProducesResponseType(typeof(Subscription), 201)]
    [ProducesResponseType(400)]
    public ActionResult<Subscription> CreateSubscription([FromBody] Subscription subscription)
    {
        if (subscription == null)
        {
            return BadRequest("Subscription cannot be null");
        }

        subscription.Id = Guid.NewGuid();
        _configurationProvider.Configuration.Subscriptions.Add(subscription);
        if (_configurationProvider.TrySave())
        {
            return CreatedAtAction(nameof(GetSubscription), new { id = subscription.Id }, subscription);
        }

        _configurationProvider.Configuration.Subscriptions.Remove(subscription);
        return BadRequest("Failed to create subscription");
    }

    /// <summary>
    /// Updates an existing subscription.
    /// </summary>
    /// <param name="id">The ID of the Subscription to update.</param>
    /// <param name="subscription">The New Subscription.</param>
    /// <returns>The Updated Subscription.</returns>
    [HttpPut("{id}")]
    [ProducesResponseType(typeof(Subscription), 200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(500)]
    [ProducesResponseType(404)]
    public ActionResult<Subscription> UpdateSubscription(Guid id, [FromBody] Subscription subscription)
    {
        if (subscription == null)
        {
            return BadRequest("Subscription cannot be null");
        }

        var existingSubscriptionIndex = _configurationProvider.Configuration.Subscriptions.FindIndex(s => s.Id == id);
        if (existingSubscriptionIndex == -1)
        {
            return NotFound("Subscription not found");
        }

        var oldSubscription = _configurationProvider.Configuration.Subscriptions[existingSubscriptionIndex];
        subscription.Id = id;

        // A run can have ended while it was edited.
        subscription.LastDownloadedTimestamp = oldSubscription.LastDownloadedTimestamp;
        _configurationProvider.Configuration.Subscriptions[existingSubscriptionIndex] = subscription;

        if (_configurationProvider.TrySave())
        {
            return Ok(subscription);
        }

        _configurationProvider.Configuration.Subscriptions[existingSubscriptionIndex] = oldSubscription;
        return BadRequest("Failed to update subscription");
    }

    /// <summary>
    /// Deletes a subscription by its ID.
    /// </summary>
    /// <param name="id">The ID of the Subscription to delete.</param>
    /// <returns>Nothing.</returns>
    [HttpDelete("{id}")]
    [ProducesResponseType(typeof(Subscription), StatusCodes.Status204NoContent)]
    [ProducesResponseType(404)]
    public ActionResult DeleteSubscription(Guid id)
    {
        var existingSubscriptionIndex = _configurationProvider.Configuration.Subscriptions.FindIndex(s => s.Id == id);
        if (existingSubscriptionIndex == -1)
        {
            return NotFound("Subscription not found");
        }

        var oldSubscription = _configurationProvider.Configuration.Subscriptions[existingSubscriptionIndex];
        _configurationProvider.Configuration.Subscriptions.RemoveAt(existingSubscriptionIndex);

        if (_configurationProvider.TrySave())
        {
            foreach (var run in _subscriptionRunner.GetRuns().Where(run => run.SubscriptionId == id))
            {
                _subscriptionRunner.Cancel(run.Id);
            }

            return NoContent();
        }

        _configurationProvider.Configuration.Subscriptions.Insert(existingSubscriptionIndex, oldSubscription);
        return BadRequest("Failed to delete subscription");
    }

    /// <summary>
    /// Resets the download history of a subscription.
    /// </summary>
    /// <param name="id">The ID of the Subscription to Reset the History.</param>
    /// <returns>Noting.</returns>
    [HttpPost("{id}/ResetHistory")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> ResetHistory(Guid id)
    {
        var subscription = _configurationProvider.Configuration.Subscriptions.FirstOrDefault(s => id == s.Id);

        if (subscription == null)
        {
            return NotFound("Subscription not found");
        }

        var oldTimestamp = subscription.LastDownloadedTimestamp;
        await _downloadHistoryRepository.RemoveBySubscriptionIdAsync(id).ConfigureAwait(false);
        subscription.LastDownloadedTimestamp = null;
        if (_configurationProvider.TrySave())
        {
            return Ok();
        }

        subscription.LastDownloadedTimestamp = oldTimestamp;
        return BadRequest("Failed to reset subscription history");
    }

    /// <summary>
    /// Processes a subscription. This will download all new items since the last download and update the last downloaded timestamp.
    /// </summary>
    /// <param name="id">The ID of the Subscription.</param>
    /// <param name="cancellationToken">The cancellationToken.</param>
    /// <returns>The number of new Items.</returns>
    [HttpPost("{id}/Process")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<int>> ProcessSubscription(Guid id, CancellationToken cancellationToken)
    {
        if (Plugin.Instance?.InitializationException is { } error)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ApiErrorDto(ApiErrorId.InitializationError, error.Message));
        }

        var subscription = _configurationProvider.Configuration.Subscriptions.FirstOrDefault(s => id == s.Id);

        if (subscription == null)
        {
            return NotFound("Subscription not found");
        }

        var run = await _subscriptionRunner.RunAsync(subscription, null, cancellationToken).ConfigureAwait(false);
        _configurationProvider.TrySave();
        return run.Status == RunStatus.Failed ? StatusCode(StatusCodes.Status500InternalServerError, run.ErrorMessage) : Ok(run.Count(RunOutcome.New));
    }

    /// <summary>
    /// Runs a subscription in the background.
    /// </summary>
    /// <param name="id">The ID of the Subscription.</param>
    /// <returns>The new run, or the one that has not ended yet.</returns>
    [HttpPost("{id}/Runs")]
    [ProducesResponseType(typeof(SubscriptionRunDto), StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<SubscriptionRunDto> StartRun(Guid id)
    {
        if (Plugin.Instance?.InitializationException is { } error)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ApiErrorDto(ApiErrorId.InitializationError, error.Message));
        }

        var subscription = _configurationProvider.Configuration.Subscriptions.FirstOrDefault(s => id == s.Id);
        return subscription is null ? NotFound("Subscription not found") : Accepted(SubscriptionRunDto.Of(_subscriptionRunner.Start(subscription)));
    }

    /// <summary>
    /// Gets the last run of each subscription and those that have not ended yet, without their decisions.
    /// </summary>
    /// <returns>The runs, newest first.</returns>
    [HttpGet("Runs")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<SubscriptionRunDto>>> GetRuns()
    {
        if (Plugin.Instance?.InitializationException is { } error)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new ApiErrorDto(ApiErrorId.InitializationError, error.Message));
        }

        // In this order: a run is only forgotten once it is in the database.
        var active = _subscriptionRunner.GetRuns();
        var ended = await _runRepository.GetLatestAsync().ConfigureAwait(false);
        var existing = _configurationProvider.Configuration.Subscriptions.Select(subscription => subscription.Id).ToHashSet();
        return Ok(active.Select(run => SubscriptionRunDto.Of(run))
            .Concat(ended.Where(run => existing.Contains(run.SubscriptionId)).Select(run => SubscriptionRunDto.Of(run)))
            .DistinctBy(run => run.Id));
    }

    /// <summary>
    /// Gets the runs of a subscription that have ended, without their decisions.
    /// </summary>
    /// <param name="id">The ID of the Subscription.</param>
    /// <returns>The runs of the last 90 days, newest first.</returns>
    [HttpGet("{id}/Runs")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<IEnumerable<SubscriptionRunDto>>> GetRunsOf(Guid id) =>
        Ok((await _runRepository.GetAllAsync(id).ConfigureAwait(false)).Select(run => SubscriptionRunDto.Of(run)));

    /// <summary>
    /// Gets a run with its decisions.
    /// </summary>
    /// <param name="runId">The ID of the run.</param>
    /// <param name="from">How many decisions to leave out, because they are known already. A run only adds new ones to the end.</param>
    /// <returns>The run.</returns>
    [HttpGet("Runs/{runId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SubscriptionRunDto>> GetRun(Guid runId, [FromQuery] int from = 0)
    {
        if (_subscriptionRunner.GetRuns().FirstOrDefault(known => known.Id == runId) is { } active)
        {
            return Ok(SubscriptionRunDto.Of(active, from));
        }

        return await _runRepository.FindAsync(runId).ConfigureAwait(false) is { } ended ? Ok(SubscriptionRunDto.Of(ended, from)) : NotFound("Run not found");
    }

    /// <summary>
    /// Ends a run. What it already put into the download queue stays there.
    /// </summary>
    /// <param name="runId">The ID of the run.</param>
    /// <returns>Nothing.</returns>
    [HttpDelete("Runs/{runId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult CancelRun(Guid runId) => _subscriptionRunner.Cancel(runId) ? NoContent() : NotFound("Run not found or already ended");

    /// <summary>
    /// Sets the active state of a subscription.
    /// </summary>
    /// <param name="id">The ID of the Subscription.</param>
    /// <param name="active">Whether the subscription should be active.</param>
    /// <returns>The updated active state.</returns>
    [HttpPost("{id}/Active")]
    [ProducesResponseType(typeof(bool), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult<bool> SetActiveState(Guid id, [FromQuery] bool active)
    {
        var subscription = _configurationProvider.Configuration.Subscriptions.FirstOrDefault(s => s.Id == id);

        if (subscription == null)
        {
            return NotFound("Subscription not found");
        }

        var oldActiveState = subscription.IsEnabled;
        subscription.IsEnabled = active;
        if (_configurationProvider.TrySave())
        {
            return Ok(subscription.IsEnabled);
        }

        subscription.IsEnabled = oldActiveState;
        return BadRequest("Failed to update subscription state");
    }

    /// <summary>
    /// Tests a subscription. This will return all items that would be downloaded if the subscription would be processed, but it won't update the last downloaded timestamp.
    /// </summary>
    /// <param name="subscription">The Subscription to Test.</param>
    /// <param name="cancellationToken">The cancellationToken.</param>
    /// <returns>All items that would be downloaded if the subscription would be processed.</returns>
    [HttpPost("Test")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<List<ResultItemDto>>> TestSubscription([FromBody] Subscription subscription, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        return Ok(await _subscriptionProcessor.TestSubscriptionAsync(subscription, new SubscriptionRun(subscription.Id, subscription.Name), cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Tests a subscription, and tells why it leaves out the other entries.
    /// </summary>
    /// <param name="subscription">The Subscription to Test.</param>
    /// <param name="cancellationToken">The cancellationToken.</param>
    /// <returns>All items that would be downloaded, and the decisions about the others.</returns>
    [HttpPost("Test/Run")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<SubscriptionTestDto>> TestRun([FromBody] Subscription subscription, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        var run = new SubscriptionRun(subscription.Id, subscription.Name);
        var items = await _subscriptionProcessor.TestSubscriptionAsync(subscription, run, cancellationToken).ToListAsync(cancellationToken).ConfigureAwait(false);
        run.End(RunStatus.Finished);
        return Ok(new SubscriptionTestDto(items, SubscriptionRunDto.Of(run, logFrom: 0)));
    }
}
