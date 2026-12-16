# Contributing

Thanks for helping. Bug reports, fixes and support for more cameras are all welcome.

## Reporting a problem

Open an issue and include:

- the camera make and model, and its firmware version if you know it
- your OS and .NET version
- what you did, what you expected, and what happened
- the camera XML file if the problem is about a feature (you can save it with `await gvcp.SaveXmlFileFromCamera(path)`)

## Building and testing

You need the .NET 10 SDK. The packages also target .NET 6 and 8.

```
dotnet build GigeVision.sln
dotnet test GigeVision.Tests
dotnet test GenICam.Tests
```

The tests do not need a camera: the end to end tests start a software camera on loopback
(see [GigeVision.Tests/Simulator](GigeVision.Tests/Simulator)). To run the tests on .NET 6, 8 and 10,
add `-p:TestAllFrameworks=true` (the .NET 6 and 8 runtimes must be installed).

If you change the stream receiver, run the receiver benchmarks before and after and put the numbers in the
pull request. They are skipped unless `GIGE_BENCH` is set:

```
GIGE_BENCH=1 dotnet test GigeVision.Tests -c Release --filter ReceiverBenchmarks --logger "console;verbosity=detailed"
```

The WPF projects build on any OS but only run on Windows.

## Pull requests

- Keep a pull request to one change, and add a test when you can.
- Do not break the public API without a good reason. Many apps use this library.
- If you change a code sample in README.md, change it in
  [GigeVision.Tests/ReadmeExamples.cs](GigeVision.Tests/ReadmeExamples.cs) too, so it keeps compiling.

Releases are described in [RELEASING.md](RELEASING.md).
