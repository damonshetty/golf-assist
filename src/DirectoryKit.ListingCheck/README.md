# DirectoryKit.ListingCheck

Site-neutral listing data checker for venue directories. Reads a JSON export (`{ meta, listings: [ {field: value} ] }`)
and a per-site JSON profile (field names, brand names, map bounds, price fields, accepted exceptions), and reports:

| Rule | Severity | Catches |
|---|---|---|
| `brand-site-name`, `brand-leftover` | error | old brand as the site name or in any listing field |
| `map-missing`, `map-malformed`, `map-placeholder`, `map-out-of-area` | error | empty course maps (no pin, 0,0, default centre, swapped or outside the area) |
| `yardage-thousands-space`, `yardage-no-number`, `yardage-out-of-range` | error | "6, 800" and impossible lengths |
| `price-malformed`, `price-label-parens`, `price-unsourced`, `price-not-official`, `price-undated`, `price-cheapest-hidden` | error | bad money values, "…2026))", prices with no official dated source, a cheaper 9-hole visitor fee only in the notes |
| `address-no-town`, `address-no-postcode`, `address-postcode-malformed`, `address-duplicate-part`, `address-shown-twice`, `address-postcode-in-street` | error | address problems, including the rendered line showing a part twice |
| `address-town-in-street` | warning | raw data repeats the town; the page relies on de-duplication |
| `checked-missing`, `checked-malformed`, `checked-future` | error | checked date problems |

Exit codes: 0 clean, 1 errors, 2 bad input. An accepted exception (id + rule + reason in the profile) turns that one
finding into a warning; it never switches a rule off. Nothing here edits data.

    dotnet run --project src/DirectoryKit.ListingCheck.Cli -- --data data/listing-check/launch92.json \
      --profile data/listing-check/ukgolfmap.profile.json [--today 2026-11-28] [--json report.json]
