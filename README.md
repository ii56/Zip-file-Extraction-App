# Zip Extractor

A tiny Windows desktop app that does one thing: extract one or more zip files to a folder you choose.

It is a single `.exe` of about 21 KB, with nothing to install.

## Download

1. Open [ZipExtractor.exe](ZipExtractor.exe) and click the **Download raw file** button.
2. Double-click the downloaded file to run it.

Windows may warn about an unknown publisher because the app is not code-signed. If you would rather not run a downloaded `.exe`, you can [build it yourself](#build-from-source).

## How to use

1. Click **Add...** and choose any number of zip files, or drag them into the window.
2. Click **Browse...** and choose where to extract to.
3. Click **Extract**. You can click **Cancel** at any time while it runs.

### Options

| Option | When ticked | When not ticked (default) |
| --- | --- | --- |
| **Put each zip in its own folder** | Each zip gets a folder named after it | Everything goes straight into the chosen folder |
| **Overwrite existing files** | Existing files with the same name are replaced | Both are kept, and the new file is saved as `name (2).txt` |

## Features

- Extracts many zip files in one go
- Shows progress and can be cancelled
- Reports damaged files and carries on with the rest
- Supports very long file paths and non-English file names
- Blocks unsafe zip entries that try to write outside the chosen folder

## Limitations

- Only `.zip` files are supported, not `.rar` or `.7z`
- Password-protected zip files are not supported

## Requirements

Windows 10 or 11 (64-bit) with .NET Framework 4.7.2 or later, which current versions of Windows already include. The app has been tested on Windows 11.

## Build from source

No Visual Studio or SDK is needed. The build script uses the C# compiler included with Windows.

1. Download or clone this repository.
2. Double-click `build.cmd`.

This creates a new `ZipExtractor.exe` in the same folder.

| File | Purpose |
| --- | --- |
| `ZipExtractor.cs` | All of the source code |
| `app.manifest` | Windows settings for display scaling and long paths |
| `build.cmd` | Builds the app |

## License

Released under the [MIT License](LICENSE).
