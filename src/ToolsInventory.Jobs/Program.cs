// The commands (run, sync-people, import) arrive with their phases. Until then every call is refused.
await Console.Error.WriteLineAsync("ToolsInventory.Jobs: no command is available in this version.");
return 2;
