using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using TiaOpenness.Contracts.Models;

namespace TiaOpenness.Gui.Services;

public interface IVersionControlClient : IDisposable
{
    public bool CanRead { get; }
    public bool CanWrite { get; }
    public Task<bool> VcSupportedAsync();
    public Task<List<WorkspaceInfo>> VcListWorkspacesAsync();
    public Task<WorkspaceInfo> VcCreateWorkspaceAsync(string name, string folderPath);
    public Task<MappingResult> VcMapProjectAsync(string? workspaceName, string? deviceId, bool dryRun);
    public Task<WorkspaceStatusReport> VcStatusAsync(string? workspaceName, bool changedOnly);
    public Task<WorkspaceDiff> VcDiffAsync(string? workspaceName, string? file);
    public Task<SyncResult> VcSyncAsync(string? workspaceName, SyncDirection direction, bool dryRun);
}
