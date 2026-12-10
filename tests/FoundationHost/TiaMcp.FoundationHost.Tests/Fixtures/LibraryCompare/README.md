# Library comparison fixtures

[FB_ValveCopy.scl](FB_ValveCopy.scl) is authored for the `ComparePlcBlockWithLibrary` tests in the layout of the repository's own
[FB_Valve2Pos source](../../../../../content/templates/standards/tiamcp.basic/sources/plc/FB_Valve2Pos.scl); it is not a Siemens file. It is a
self-built copy of the library valve with deliberate differences: `CycleMs` is `Int` instead of `DInt`, `TravelTimeoutMs` and the static
`Hmi` are missing, `CloseCommand` is an InOut instead of an Output, `Mode` is an extra input, the CASE selector `#statStep` has a state that
is never entered (3), a state that is never left (2) and a jump to an undefined state (9), the block uses standard access and writes the
absolute address `%M10.0`.

The library side is the `example.components` package that `ComponentLibraryFixture` installs into a temporary data directory.
