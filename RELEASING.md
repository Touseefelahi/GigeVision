# Releasing to NuGet

The `NuGet` GitHub Action ([.github/workflows/nuget.yml](.github/workflows/nuget.yml)) builds, tests and packs
GigeVision.Core, GenICam, GigeVision.OpenCV, GigeVision.Avalonia and Gige.DeviceControl.Wpf.
Pushes to master and pull requests only build, test and pack. Nothing is published from them.

## Publish a release

Each package has its own `<Version>` in its .csproj. Bump only the packages that changed, merge, then:

- **Tag a release.** `git tag v3.0.1 && git push origin v3.0.1`. Every package keeps the version in its .csproj.
  The tag must match the version of GigeVision.Core, otherwise the run stops before anything is published.
- **Run the workflow by hand.** Actions > NuGet > Run workflow. Leave the version empty to use the `<Version>` in
  each .csproj (same as a tag). Only a version you type (for example `3.1.0-beta1`) is forced on every package.
  Untick "Push the packages" to only test the nuget.org login.

Versions that are already on nuget.org are skipped, so packages you did not bump are left alone and running it twice is safe.

## How publishing is set up

Publishing uses nuget.org Trusted Publishing, so no API key is stored in the repository.

1. On nuget.org: your profile > Trusted Publishing > a policy with owner `Touseefelahi`, repository `GigeVision`
   and workflow file `nuget.yml`.
2. In this repository: Settings > Secrets and variables > Actions > secret `NUGET_USER` set to the nuget.org profile name.

The package metadata shared by all packages (authors, icon, readme, symbols) is in
[Directory.Build.props](Directory.Build.props). Each .csproj has its own id, description, version and license.
The README.md in the repository root is packed into every package and shown on nuget.org,
so links in it should be full GitHub URLs.
