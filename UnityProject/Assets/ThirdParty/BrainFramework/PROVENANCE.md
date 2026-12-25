# BrainFramework Provenance

- **Upstream Repository**: https://github.com/NgoThao0111/BrainSelector
- **Upstream Path**: `Assets/Script/BrainFramework/`
- **Pinned Commit SHA**: `f90b73c` (branch `main`)
- **Author**: Ngo Thanh Thao (20235837)

## Vendoring Policy

All upstream source files in this directory are pinned **100% verbatim and unmodified** for clean upstream git synchronization and transparent attribution.

- **Do NOT edit** any upstream `.cs` or `README.md` file inside `UnityProject/Assets/ThirdParty/BrainFramework/`.
- Local assembly definitions (`BrainFramework.asmdef`, `Editor/BrainFramework.Editor.asmdef`) and this `PROVENANCE.md` are the only added packaging files.
- All bug workarounds, runtime wrappers, and improvements live strictly outside this directory in `Project.Runtime.Traffic.BrainAdapter/Improvements/`.

## Pinned Upstream Files (11)

- `Brain.cs`
- `BrainContext.cs`
- `BrainReport.cs`
- `BrainRuntime.cs`
- `BrainScope.cs`
- `BrainSelector.cs`
- `FileKnowledgeSource.cs`
- `IWorldSnapshot.cs`
- `KnowledgeStore.cs`
- `README.md`
- `Editor/BrainRuntimeEditor.cs`
