// Avalonia's UI thread is one per process and belongs to whichever thread touches it first: the headless
// session's thread (renders) must not race a test that touches Avalonia on an xunit worker.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
