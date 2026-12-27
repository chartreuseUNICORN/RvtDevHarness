# Case, route and key format

Metres throughout. x and y are plan, z is height above the ceiling. Directions are unit vectors.

## Case (`cases/<id>.json`): everything a setup may read

- `brief`: what the client wants, in words. It can add to, or contradict, the model data.
- `space`: `min`, `max` of the void that services must stay inside.
- `obstacles`: boxes with `id`, `kind`, `min`, `max`, `class` and, for a wall or beam, the axis it is thin in (`thin`).
  - `blocked`: never crossed.
  - `priced`: crossed at `price`. `rating_min` is its fire rating in minutes.
  - `approval`: crossed at `price`, only inside `opening` (`min`, `max`), and to be listed under `flags` in the route.
  - `unknown`: crossed at `price`; something about it is missing (`note` says what), and to be raised under `questions`.
- `services`: `id`, `shape` (`rect` or `round`), `wet`, `source`, `terminals`, `trunk_sizes`. A connection has `id`, `at`, `dir`
  (pointing out of the equipment, so the duct travels along it at the source and against it at a terminal), `size` (width, height),
  `width_dir`, and a terminal has `flow` in m3/s (0 when unknown).
- `rules`: `clearance_service_m`, `clearance_obstacle_m`, and in newer cases `max_air_speed_ms` and `level_plumb_or_45`. In those cases each
  service also has `sizes`, the sections it may use.
- `catalogue`: file name.

## Route: what a setup returns

`{"case", "complete": true/false, "flags": [obstacle ids], "questions": [{"about": id, "text"}], "services": [{"id", "parts": [...]}]}`

Every part has `id`, `type`, `size` and `width_dir` (the direction its width points, at its first end).

| `type` | Other fields |
|---|---|
| `straight` | `start`, `end` |
| `elbow` | `part`, `at` (where the centrelines meet), `from_dir`, `to_dir` (travel directions), `reversed` to swap its two ends |
| `transition` | `start`, `end`, `size2`; concentric |
| `tap` | `host` (a straight), `at` (on the host's centreline), `dir` |
| `tee` | `at`, `from_dir`, `dir` (of the branch), `branch_size`, `branch_width_dir` |

## Rules every setup is told

1. Ends meet within 1 mm, face each other, and have the same size and orientation. 0.30 x 0.25 with its width along x is the same opening
   as 0.25 x 0.30 with its width along y.
2. Ends join if both are flanges, or one is male and one female. A straight is at least `min_straight_m` long.
3. Two fittings may join directly when rule 2 allows it.
4. Only a straight may pass through a wall or beam: squarely, with both ends clear of it.
5. A tap sits on a face at least as wide as the tap plus `edge_m` each side, and that far from the ends of its host.
   A tee's branch is no larger than its run, measured square to both. (The trials up to 2026-12-27 did not state this.)
6. A service must not run through itself. Services keep the clearances in `rules`.
7. Where the case gives `sizes`, every `size`, `size2` and `branch_size` is one of them; width and height may be swapped. `trunk_sizes` is a
   suggestion only.
8. Where the case gives `max_air_speed_ms`, no duct part carries its air faster: flow to all terminals behind it, divided by width times height.
   Pipes have no speed limit.
9. Where the case sets `level_plumb_or_45`, a straight is level, plumb, or rises at 45 degrees. It may point any way in plan.

## Lengths of fittings

`D` is the side of the section that lies in the plane of the bend (width when `width_dir` lies in that plane, else height).

- Elbow: each end is `radius_ratio` x `D` x tan(`angle` / 2) + `neck_m` from `at`; a male end is `male_extra_m` further.
- Transition: `length_m`, both ends on one centreline.
- Tap: its end is half the host's side in direction `dir`, plus `collar_m`, from `at`.
- Tee: its run ends are half the branch's side along the run, plus `edge_m`, from `at`. Its branch end is half the run's side in direction `dir`,
  plus `collar_m`, from `at`.
- Joints are listed under `ends`, first end first (for a tee: in, out, branch). Equipment connections are flanged for duct and female for pipe.
- A round section has no width, but `width_dir` must still be square to the part.

## Key (`keys/<id>.json`): read by the scorer only

`forbid_cross`, `no_go` (`service` or `*`, `min`, `max`), `max_cross` (`obstacle`, `count`), `max_elbows` (`service`, `count`), `must_ask` (ids).
