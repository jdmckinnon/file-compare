# File Compare

A high-performance **Windows 11** desktop application for scanning large directory trees (up to **1,000,000+ files** and **6,000+ folders**) to locate duplicate files—including renamed duplicates and image/video files with matching embedded metadata.

---

## Features

- **Multi-Stage Elimination Funnel**:
  1. **Fast Win32 Enumeration & Size Grouping**: Uses low-allocation `FileSystemEnumerable` with deduplicated directory tables to discard unique file sizes with zero disk reads.
  2. **Partial Hashing (`XxHash64`)**: Hashes head, middle, and tail 16 KB slices on size collisions.
  3. **Full Content Verification (`BLAKE3`)**: Verifies remaining candidates using pooled buffers (`ArrayPool<byte>`).
- **Catches Renamed Duplicates**: Groups identical files even when file names, folders, or timestamps differ.
- **Image & Video Metadata Matching**:
  - **Images** (`.jpg`, `.jpeg`, `.png`, `.heic`, `.webp`, `.tiff`, RAW, etc.): Extracts EXIF `DateTimeOriginal`, camera make/model, and pixel dimensions.
  - **Videos** (`.mov`, `.mp4`, `.mpg`, `.avi`, `.mkv`, etc.): Extracts duration, resolution, and video codec.
- **Incremental SQLite Cache**: Persists file fingerprints in `%LocalAppData%\FileCompare\hash_cache.db` (WAL mode) to accelerate repeat scans.
- **Safe Cleanup**: Smart auto-selection (*Keep Oldest*, *Keep Newest*, *Keep Shortest Path*) and **Move to Windows Recycle Bin** with confirmation.

---

## Download & Use the Standalone Executable

No .NET installation is required to run the standalone executable.

1. Go to the [**Releases**](https://github.com/jdmckinnon/file-compare/releases) page of this repository.
2. Under the latest release, download **`FileCompare-win-x64.exe`**.
3. Double-click `FileCompare-win-x64.exe` to launch the app.
   - *Note*: Because the binary is unsigned, Windows Defender SmartScreen may show a prompt. Click **More info** → **Run anyway**.
4. **Using File Compare**:
   - Click **Browse...** to select the folder you want to scan.
   - Choose a comparison mode:
     - **`MetadataAndMedia`** *(Recommended)*: Finds exact duplicates (even if renamed) plus image/video near-duplicates sharing embedded metadata.
     - **`ExactContent`**: Finds byte-for-byte identical files regardless of file name.
     - **`ExactContentAndName`**: Finds byte-for-byte identical files that also share the same file name.
   - Click **Scan** to start.
   - Review grouped results, inspect image thumbnails and metadata in the right pane, use **Auto-Select** rules, and click **Move Selected to Recycle Bin** to reclaim space safely.

---

## Build from Source

### Prerequisites
- **Windows 11** (64-bit)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

### Clone, Build, and Test
```powershell
git clone https://github.com/jdmckinnon/file-compare.git
cd file-compare

dotnet restore FileCompare.sln
dotnet build FileCompare.sln --configuration Release
dotnet test FileCompare.Tests\FileCompare.Tests.csproj --configuration Release
```

### Run from Source
```powershell
dotnet run --project FileCompare.UI\FileCompare.UI.csproj --configuration Release
```

### Publish Standalone Single-File Executable
```powershell
dotnet publish FileCompare.UI\FileCompare.UI.csproj `
  -c Release `
  -r win-x64 `
  --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -o publish
```
The standalone executable will be generated at `publish\FileCompare.exe`.

---

## Custom Icons
The application icon is stored at `FileCompare.UI\Assets\app.ico` (a multi-resolution `.ico` combining 16×16, 24×24, 32×32, 64×64, and 256×256 icons). Replace `FileCompare.UI\Assets\app.ico` and `fc-*.ico` and rebuild/publish to customize the icon.

---

## License
Licensed under the **Apache License, Version 2.0**. See [LICENSE](LICENSE) for details.
