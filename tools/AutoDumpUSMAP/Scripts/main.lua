-- Dumps Mappings.usmap once, 20 s after the game starts (for the preset editor's model exporter).
ExecuteWithDelay(20000, function()
    print("[AutoDumpUSMAP] dumping mappings...\n")
    DumpUSMAP()
    print("[AutoDumpUSMAP] done\n")
end)
