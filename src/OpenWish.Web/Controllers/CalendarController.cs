using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenWish.Shared.Models;
using OpenWish.Shared.Services;
using OpenWish.Web.Services;

namespace OpenWish.Web.Controllers;

/// <summary>Calendar files the event and dashboard pages link to for download.</summary>
[ApiController]
[Authorize]
public class CalendarController(
    IEventService eventService,
    IBirthdayService birthdayService,
    ApiUserContextService userContextService) : ControllerBase
{
    private const string CalendarContentType = "text/calendar; charset=utf-8";

    [HttpGet("api/events/{publicId}/calendar.ics")]
    public async Task<IActionResult> GetEventCalendarFile(string publicId)
    {
        var userId = await userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        try
        {
            var evt = await eventService.GetEventByPublicIdAsync(publicId, userId);
            if (!EventCalendar.CanDownload(evt, userId))
            {
                return Forbid();
            }

            var eventUrl = $"{Request.Scheme}://{Request.Host}/events/{Uri.EscapeDataString(evt.PublicId)}";
            var calendar = EventCalendar.BuildIcs(evt, eventUrl, DateTimeOffset.UtcNow);
            return File(Encoding.UTF8.GetBytes(calendar), CalendarContentType, EventCalendar.FileName(evt));
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpGet("api/birthdays/calendar.ics")]
    public async Task<IActionResult> GetBirthdayCalendarFile()
    {
        var userId = await userContextService.GetUserIdAsync();
        if (userId is null)
        {
            return Unauthorized();
        }

        var birthdays = await birthdayService.GetUpcomingBirthdaysAsync(userId, 366);
        var appUrl = $"{Request.Scheme}://{Request.Host}";
        var calendar = BirthdayCalendarFile.BuildIcs(
            birthdays, appUrl, DateOnly.FromDateTime(DateTime.UtcNow), DateTimeOffset.UtcNow);
        return File(Encoding.UTF8.GetBytes(calendar), CalendarContentType, BirthdayCalendarFile.FileName);
    }
}