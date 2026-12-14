# KrnlOffsetGenerator

Windows 11 x64 kernel offset generator. The application queries the Winbindex index for the latest `ntoskrnl.exe` binary of each Windows 11 family, downloads the binary and the matching PDB from the Microsoft Symbol Server, reads `_EPROCESS`, `_KPROCESS`, `_ETHREAD`, `_KTHREAD` and `_KTRAP_FRAME` field offsets from the PDB type stream, and writes a comment-free `KRNLOffsets.h`.

## Modes

- Basic: the 13 core offsets used by the hypervisor consumer, simplified results.
- Advanced: all 291 registered offsets across `_EPROCESS`, `_KPROCESS`, `_ETHREAD`, `_KTHREAD`, `_KTRAP_FRAME`, `_KPRCB`, `_PEB`, `_MMVAD_SHORT`, `_HANDLE_TABLE`, `_OBJECT_HEADER` and `_TOKEN`, including critical fields such as `SessionProcessLinks`, `VadRoot`, `Cid`, `Teb`, `KernelStack`, `Rsp`, `Rax`, `CurrentThread` and `ImageBaseAddress`, with a full build by offset matrix and a detailed log.

## Supported families

Windows 11 21H2 (22000), 22H2 (22621), 23H2 (22631), 24H2 (26100), 25H2 (26200) and 26H1 (28000), x64 only.

## Run

```powershell
dotnet run --project src\KrnlOffsetGenerator.App\KrnlOffsetGenerator.App.csproj
```

Select builds and offsets, run Download && Extract, then Generate Header. The default output path is `output\KRNLOffsets.h` in the repository root. Downloaded updates and symbols are cached under `%LOCALAPPDATA%\KrnlOffsetGenerator\cache` and are never committed.

## Self tests

```powershell
dotnet run --project tests\KrnlOffsetGenerator.Tests\KrnlOffsetGenerator.Tests.csproj
```

The extractor verification mode downloads the PDB for a local kernel image from the Microsoft Symbol Server and prints every registered offset:

```powershell
dotnet run --project tests\KrnlOffsetGenerator.Tests\KrnlOffsetGenerator.Tests.csproj -- extract-symbol C:\Windows\System32\ntoskrnl.exe
```
