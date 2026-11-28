# DirectoryKit.Trips

Site-neutral trip planner used behind UK Golf Map's `/trip-planner/` (`GET /api/trips/plan` in GolfAssist.Api).

* **Why each venue is listed**: every item carries `reasons` (distance from the base, visitor access with the
  official check date, the rank fee and where/when it was checked) and `cautions` (approximate pin, price-list
  season, visitor days not listed, "can't say if within budget").
* **Ranks only on hand-checked fees**: a fee ranks only when the site marks it `hand_checked` (golf: `prices_checked`
  is a date set after a person read the club's own price list). Undated, auto-read or short-round-only fees, distance,
  approximate pins, visitor notes and booking links never change the order. Unranked venues are listed A to Z.
* Over-budget venues (hand-checked fee above the cap) are left out and counted in `excluded` with the reason.
* Wording (`course/courses`, `club`), visitor access codes and which fee kinds can rank are a `TripProfile`, so a
  fishing directory can reuse it (e.g. `swim/swims`, `fishery`, `day ticket`).

Data: `tools/trips/export-trip-venues.php` -> `data/trips/launch92.json` (re-export after listing changes).
