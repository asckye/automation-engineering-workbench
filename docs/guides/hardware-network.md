# Hardware and network configuration

Hardware and network tools use the Foundation adapters on releases with the required API. Inspect [version support](../reference/version-tools.md) and `GetToolUsage` for the selected release; unavailable actions are refused before native calls.

## Read, plan, apply and check

To deliver an IO list, take the exact PLC `softwarePath`, station `devicePath` and address-controller CPU `itemPath` from `GetProjectTree` and call `AnalyzePlcIoList`. Select the tag-table `groupPath` and, on V16–V21, an optional `unitName`. Open `io-list.xlsx` and the three CSVs in `data.files` to review overlapping addresses, tags without hardware and hardware without tags. JSON shows the first 500 rows. The workbook contains the full table. `notRead` identifies missing evidence; `io-list.summary.json` in `data.files` records whether every selected table and address was read, so the files alone show a partial list. `commentCulture` identifies the tag comment language. Set `fileLanguage` to `en` for English headings (default `zh-CN`). The read covers addresses registered at that CPU within the selected tag-table scope. An empty discrepancy list cannot establish wiring completeness.

In each JSON row, `ownerPath` names the address owner, and `slotPath` names the item that supplies the slot, type name and order number (the owner or its nearest ancestor with an order number).

1. Connect to the intended project and use `GetProjectTree` / `GetDeviceItemTree` to obtain actual device-item paths.
2. Read `GetDeviceItemNetworkInfo` for interfaces, nodes and current attributes.
3. Read `GetToolUsage(toolName="PlanHardwareNetworkConfiguration")` and prepare a plan using those paths.
4. Apply the relevant operation with its own `GetToolUsage` example.
5. Inspect applied/rejected entries and read back the selected node or CPU settings.
6. Compile the relevant project configuration and save after reviewing diagnostics.

| Tool | Purpose |
|---|---|
| `PlanHardwareNetworkConfiguration` | Offline plan; does not modify TIA |
| `EnsureSubnet` | Create or reuse an Industrial Ethernet / PROFINET subnet |
| `AttachDeviceNodeToSubnet` | Attach a selected interface node |
| `SetPlcCpuSettings` | Write exact exposed CPU device-item attributes |

Use interface indexes returned for the actual device. `settings.exactAttributes` contains exact attribute names; convenient words such as `ip` are not automatically aliases for a writable TIA property. Values such as addresses and subnet names come from the intended network configuration, not copied example values.

These operations edit offline engineering configuration. Their readback confirms the project state, not connectivity to a running CPU. Hardware device creation examples are available via `GetToolUsage(exampleId="sequence/hardware-device")` where listed for the selected release; live reads are covered separately in [online monitoring](online-monitoring.md).
