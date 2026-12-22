using Application.Modules.Auth;
using Application.Modules.Trips;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Persistance;

namespace SweetHomeApi.Controllers.Trips;

[ApiController]
[Authorize]
[Route("api/Trips")]
public sealed class TripsController(SweetHomeDbContext db, UserManager<ApplicationUser> users) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        if (users.GetUserId(User) is not { } userId) return Unauthorized();
        var trips = await db.Trips.AsNoTracking().Where(trip => trip.UserId == userId)
            .OrderBy(trip => trip.Name).ThenBy(trip => trip.Id).ToListAsync(cancellationToken);
        return Ok(trips.Select(TripDto.FromTrip).ToArray());
    }

    [HttpPut("{id}")]
    [Consumes("application/json")]
    [RequestSizeLimit(1_048_576)]
    public async Task<IActionResult> Put(string id, TripDto dto, CancellationToken cancellationToken)
    {
        if (users.GetUserId(User) is not { } userId) return Unauthorized();
        if (!dto.IsValidFor(id)) return BadRequest();

        var trip = dto.ToTrip(userId);
        if (dto.Version == 0) db.Trips.Add(trip);
        else db.Trips.Update(trip);

        // EF tracks the submitted version for the WHERE clause. A fresh, JS-safe token
        // also invalidates stale clients after deleting and recreating a guide city.
        trip.Version = Random.Shared.NextInt64(1, 1L << 53);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return Ok(TripDto.FromTrip(trip));
        }
        catch (DbUpdateConcurrencyException) { return Conflict(); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "PK_Trips" })
        {
            return Conflict();
        }
    }

    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(string id, [FromQuery] long version, CancellationToken cancellationToken)
    {
        if (users.GetUserId(User) is not { } userId) return Unauthorized();
        if (!TripDto.ValidId(id) || version <= 0) return BadRequest();
        db.Trips.Remove(new Trip { UserId = userId, Id = id, Version = version });
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return NoContent();
        }
        catch (DbUpdateConcurrencyException) { return Conflict(); }
    }
}
