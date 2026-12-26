-- Optional ViceLua / ViceMenu side of the read-only companion bridge.
-- API references and attribution in README.md. No commands are read from disk.
local function snapshot()
    local ped = vh.native("PLAYER::PLAYER_PED_ID")
    if not ped or ped == 0 then return end
    local hour = vh.native("CLOCK::GET_CLOCK_HOURS")
    local minute = vh.native("CLOCK::GET_CLOCK_MINUTES")
    local hp = vh.native("ENTITY::GET_ENTITY_HEALTH", ped)
    local maximum = vh.native("ENTITY::GET_ENTITY_MAX_HEALTH", ped, false)
    vh.write_file("state.txt", string.format("%d %d %d %d", hour, minute, hp, maximum))
end

vh.every(3000, function()
    -- Loading screens and character changes can temporarily invalidate the ped.
    pcall(snapshot)
end)
