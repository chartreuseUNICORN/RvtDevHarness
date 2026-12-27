# Routing guide for an agent (draft, not tested)

Written from 36 trial runs in which an agent laid out ducts and pipes without a routing engine. The sizes in the study's catalogue are placeholders;
take the project's own.

## Before drawing

1. Read the brief against the model. Where they differ, the brief is right. Add what it mentions and the model lacks (a hatch, a raised ceiling, an old
   main) as obstacles, and list what only the client can settle.
2. Plan by hand first: which trunk runs at which height, which services cross, and where a wall crossing can be shared. Then let a small script turn
   centrelines into parts. The quickest clean floors were made this way.
3. Use a path search for crowded plant rooms, and reroute services around each other until nothing clashes.

## Rules that are easy to miss

- A tee's branch is no taller than its run. Turning a section by 90 degrees can break this. Use a transition first, or a tap.
- A tap needs its own width plus an edge on both sides of the face it sits on, and the same distance from the duct's ends.
- Two fittings may join directly when their ends allow it: flange to flange, or male to female. Use a street elbow where space is short, not a stub.
- 0.30 x 0.25 with its width along x is the same opening as 0.25 x 0.30 with its width along y.
- Measure clearance from the real shape of an elbow, and round pipes as round.
- Only a straight passes through a wall or beam, squarely, with both ends clear.

## Before saying it is finished

1. Check the finished route with code that reads only the route, not the code that made it: joints, sizes, air speed, slopes, taps and tees, clearances
   between every pair of services, wall crossings, and every terminal connected.
2. Test clearances with a margin of 1 mm. The one clash an agent missed was a 44 mm gap where 50 mm was required.
3. Go through the brief once more, sentence by sentence, against the finished route.
4. Say plainly what sits exactly on a limit and what was not checked.
