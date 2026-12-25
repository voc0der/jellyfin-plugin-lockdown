using Xunit.Sdk;
using Xunit.v3;

// The kill switch reads an environment variable, which every test in the process would see.
[assembly: Parallelization(Mode = ParallelMode.None)]
