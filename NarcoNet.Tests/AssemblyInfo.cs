// Some tests set the process working directory, because the server resolves the game root as
// CWD/.. and there is no seam to inject it yet. That is process-global state, so running test
// classes in parallel would make unrelated tests observe it. The whole suite runs in well under a
// second, so serialising it costs nothing and removes an entire class of flakiness.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
