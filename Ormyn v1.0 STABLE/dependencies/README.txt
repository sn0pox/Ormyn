Bundled NuGet package source for the Ormyn project:

- NAudio.Wasapi 2.2.1
- NAudio.Core 2.2.1 (NAudio.Wasapi dependency)
- System.Management 8.0.0
- System.CodeDom 8.0.0 (System.Management dependency)

build.bat restores these local packages before publishing. NuGet.org is also configured as a fallback source for SDK/reference packs or any additional restore requirements.
