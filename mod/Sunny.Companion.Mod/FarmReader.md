# 01B • Post-load observation

The Windows owner report for #140 at 564c08d55bf276d6ff7cf845c0c9ce238a218111
confirmed both builds with zero warnings and errors. This reader needs a new compile check.

FarmReader.Read is a detached, single-player, main-thread candidate. There is
no event subscription or command. Entry remains closed. The reader scans the
global location list and reachable instanced building interiors. Counts cover
only those collections. A missing map or repeated location reference stops
the scan. The probe checks for one Sunny in the scanned character lists, one
Farm, Home and Yard, and a unique stable owner of the global yard. It samples
the front tile using map layers, warp positions, passability and occupancy.
A farmer standing there can count as an obstruction.

Observed means the sampled front tile passed these checks. It cannot prove a
whole route, current NPC schedule, safe placement, or permission to travel.
No previous landing survives a failed read. No data is written to save files,
game state or logs by the probe. Engine getter behaviour still needs review.

Do not call the reader from the #140 asset request. That load can precede
the yard and NPC. Future work must separate base map creation from a
post-load connection, revalidate both ends, and handle removal or movement
during a visit. No live world, config, manifest or trial approval is included.
