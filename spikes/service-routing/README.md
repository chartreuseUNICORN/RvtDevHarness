# Service-routing spike

Throwaway experiments behind the duct and pipe routing proposal. Nothing here touches Revit, and nothing here ships:
the pilot solver would be C# next to the CLI, outside Revit.

| Script | Question |
|---|---|
| `routing_spike.py` | Can four services (20 terminals) share a 40 x 25 m ceiling void without clashes, and what does the treatment of walls and beams change? |
| `fitting_spike.py` | Does searching over whole fittings find buildable runs that "centreline first, fittings later" misses? |
| `tight_spike.py` | The same in 1-3 m connections among random boxes, where fitting-to-fitting joints matter |
| `combined_spike.py` | Can four services negotiate for space when each is made only of whole fittings and taps, read from a catalogue file? |
| `tradeoff_spike.py` | How much pressure loss does extra duct buy, and how many designs are worth showing? |

    pip install numpy scipy numba
    python routing_spike.py && python fitting_spike.py && python tight_spike.py && python tradeoff_spike.py && python combined_spike.py

Each script takes 20 random floors (300 pockets for `tight_spike.py`) on 4 processes; the seeds are fixed.

## Results, 2026-12-26

**Clash avoidance, 20 floors.** "Clean" = every terminal reached and no overlap between services.

| Variant | Clean floors | Terminals reached |
|---|---|---|
| Every modelled solid blocks | 0 | 0% |
| Walls ignored, beams solid | 1 | 76% |
| Walls and beam webs classified, services routed in a fixed order | 9 | 95% |
| Walls and beam webs classified, services negotiate for space | 18 | 99% |

The last variant took a median 2.5 s a floor (3.6 s at most). On the two floors it did not finish, 18 of 20 terminals were reached.

**Fittings.** Runs with a clash-free centreline that can be built from the catalogue:

| Catalogue | Long runs, 0.7 x 0.4 m (149) | Long runs, 0.3 x 0.3 m (160) | Tight pockets, 0.3 x 0.3 m (300) |
|---|---|---|---|
| | fitted afterwards / searched | fitted afterwards / searched | fitted afterwards / searched |
| Radius elbow only, straight between fittings | 0 / 0 | 0 / 6 | 29 / 113 |
| Two elbows and offsets, straight between fittings | 0 / 149 | 15 / 160 | 65 / 289 |
| Two elbows and offsets, fitting-to-fitting | 37 / 149 | 53 / 160 | 121 / 299 |

In tight pockets, fitting-to-fitting was cheaper in 195 of the 288 cases both catalogues solved. On the long runs it made no
difference to the median cost once the search could use offsets.

**Cost against pressure loss, one supply tree.** 19 of 20 floors had a complete design. Of 28 combinations of trunk size and
bend price, a median of 9 were worth showing (no other was both cheaper and lower-loss). From cheapest to lowest-loss, the
median floor cost 47% more and lost 81% less pressure.

**Clash avoidance with whole parts, 20 floors** (`combined_spike.py`). 17 floors finished clean and 375 of 400 terminals were
reached, in a median 16 s a floor (27 s at most) and about 55 fittings and taps. Demanding 0.3 m of straight between fittings
gave the same counts. On two of the three failures a trunk could not pass a beam, which also cost every branch of that trunk.

`catalogue.placeholder.json` is the format a calibration tool would write. The prototype will fill it from standard Revit duct
components; the values in it now are invented.

## What these numbers do not show

- The floors are invented. Every room is closed to the slab, which is why the literal reading reaches nothing.
  Real models will be messier in other ways.
- Terminals sit 0.3 m below the shaft connection on the long runs, and two radius elbows need far more height than that. The
  zero for "radius elbow only" follows from that geometry; it is not a success rate to expect.
- Prices, take-outs and loss factors are placeholders, not SMACNA or ASHRAE values. Compare rows; do not quote the figures.
- "Fitted afterwards" checks one centreline, chosen without knowing the parts. It does not try to repair it.
- Trunks keep one size. Tees, hangers, access, insulation joints, slope and maintenance space are missing.
- The fitting search does not know where its own duct already is. Routes that loop through themselves are counted as failures
  (1 to 22 of 300 in the tight pockets, none on the long runs).
- Taps in `combined_spike.py` are plain straight stubs on the trunk. Tees, transitions and taps on branches are missing.
