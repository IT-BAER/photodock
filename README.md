# Photodock

A free Windows 11 photo app: view, edit, and import photos and videos from your phone. No cloud, no account, no telemetry.

Photodock brings back the phone import that Windows Photos used to have: connect the phone with USB, see what is new since the last import, and copy it into a dated folder in Pictures. When a phone has HEIC photos, a small popup shows where to set the phone to send JPEG instead.

**Status:** version 1.0 is complete. It will be available free of charge in the Microsoft Store after certification by Microsoft. The app follows the Windows display language and has ten languages. Specification: [docs/SPEC.md](docs/SPEC.md).

## Build

Requires the .NET 10 SDK and Windows 11.

```powershell
dotnet build Photodock.slnx
dotnet test --solution Photodock.slnx
```

Run `src/Photodock.App/bin/x64/Debug/net10.0-windows10.0.22621.0/Photodock.exe`. Connect the phone with USB, unlock it, and choose **File transfer**.

Store package (x64 MSIX, unsigned): `pwsh tools/Build-Store.ps1`. After a dependency changed, run `pwsh tools/Build-Notices.ps1`.

## Privacy

Photodock sends no data. See [PRIVACY.md](PRIVACY.md).

## License

[MIT](LICENSE). Third-party software: [THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
