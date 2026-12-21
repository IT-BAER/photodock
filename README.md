# Photodock

A free Windows 11 photo app: view, edit, and import photos and videos from your phone. No cloud, no account, no telemetry.

Photodock brings back the phone import that Windows Photos used to have: connect the phone with USB, see what is new since the last import, and copy it into a dated folder in Pictures.

**Status:** in development, not released yet. Phone import, the new-photos notification, the photo catalog with search the full view and the editor work; the Store package follows. See [docs/SPEC.md](docs/SPEC.md).

## Build

Requires the .NET 10 SDK and Windows 11.

```powershell
dotnet build Photodock.slnx
dotnet test --solution Photodock.slnx
```

Run `src/Photodock.App/bin/x64/Debug/net10.0-windows10.0.22621.0/Photodock.exe`. Connect the phone with USB, unlock it, and choose **File transfer**.

## License

[MIT](LICENSE)
