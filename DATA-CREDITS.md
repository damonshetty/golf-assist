# Data credits

| Data | Where | Licence | Attribution |
|---|---|---|---|
| Course facts (holes, type, visitor policy, facilities, fees with checked dates, official URLs) | `data/sample/courses.sample.json` (fixture), `data/courses.json` (full export, not committed) | Golf Directory's own research, checked by hand on each club's official website. All rights reserved. | – |
| GB postcode district and sector centres | `data/geo/postcode-centroids.json` | Open Government Licence v3.0 (ONS Postcode Directory; OS and Royal Mail data), via Doogal's district/sector downloads, snapshot 6 Oct 2026 | Contains OS data © Crown copyright and database right; contains Royal Mail data © Royal Mail copyright and database right; contains National Statistics data © Crown copyright and database right. |
| Town locations | computed at start-up | – | Mean of the clubhouse pins of the courses we list in that town (approximate; labelled as such in every response). No OpenStreetMap or other third-party place data is used. |

Northern Ireland (BT) postcodes are deliberately not included: they are not under the OGL.
Clubhouse pins come from the Golf Directory listings (each one checked against the club's address; see the directory repo's DATA-LICENCES.md for the pin sources).
