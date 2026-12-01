local root = 'D:/Art/SW Code Zero Unity/'
local function env(name) return os and os.getenv and os.getenv(name) end
local first = tonumber(TIMING_FIRST_POLL or env('TIMING_FIRST_POLL')) or 0
local last = tonumber(TIMING_LAST_POLL or env('TIMING_LAST_POLL'))
local mode = TIMING_MODE or env('TIMING_MODE')
local instructions = mode == 'loader'
local resident = mode == 'resident'
local tracePpu = env('TIMING_PPU') == '1'
local padFirst = tonumber(env('TIMING_PAD_FIRST'))
local padLast = tonumber(env('TIMING_PAD_LAST'))
local padByte = tonumber(env('TIMING_PAD_BYTE'))
if padFirst then assert(padLast and padByte and padFirst >= 1 and padLast >= padFirst and padByte >= 0 and padByte <= 255) end
local source = assert(io.open(root .. (TIMING_SESSION or env('TIMING_SESSION') or 'Art/Playthroughs/20261019T212535Z') .. '/input.bin', 'rb'))
local input = source:read('*a')
source:close()
local out = assert(io.open(root .. (TIMING_OUTPUT or env('TIMING_OUTPUT') or 'Art/Temp/frame_timing') .. '.csv', 'w'))
out:write('poll,cycle,pc,bank,x,y,sp,e4,bracket,a,f5,f6,r25,r23,r05,returnPc,pressed,held')
if tracePpu then out:write(',ppuFrame,scanline,dot') end
out:write('\n')
local poll = 0
local finished = false
local inNmi = false
local names = {'right','left','down','up','start','select','b','a'}
local function log(pc)
    if finished or poll < first then return end
    local state = emu.getState()
    local sp = state['cpu.sp']
    local returnPc = 0
    if pc == 0xC000 then
        returnPc = emu.read(0x100+(sp+2)%256,emu.memType.nesRam)
            + 256*emu.read(0x100+(sp+3)%256,emu.memType.nesRam)
    end
    out:write(string.format('%d,%d,%04X,%02X,%02X,%02X,%02X,%02X,%02X,%02X,%02X,%02X,%02X,%02X,%02X,%04X,%02X,%02X', poll,
        state['cpu.cycleCount'], pc, emu.read(0xF1,emu.memType.nesRam),
        state['cpu.x'],state['cpu.y'],state['cpu.sp'],
        emu.read(0xE4,emu.memType.nesRam),emu.read(0x9A,emu.memType.nesRam),state['cpu.a'],
        emu.read(0xF5,emu.memType.nesRam),emu.read(0xF6,emu.memType.nesRam),
        emu.read(0x25,emu.memType.nesRam),emu.read(0x23,emu.memType.nesRam),emu.read(0x05,emu.memType.nesRam),returnPc,
        emu.read(0x14,emu.memType.nesRam),emu.read(0x16,emu.memType.nesRam)))
    if tracePpu then out:write(string.format(',%d,%d,%d',state['ppu.frameCount'],state['ppu.scanline'],state['ppu.cycle'])) end
    out:write('\n')
end
local marks = {0xC000,0xC023,0xC0A1,0xC0BF,0xC0DC,0xC0F6,0xC0F9,0xC114,
    0xFECF,0xC162,0xCAE2,0xCA40,0xCA59,0xCA6B,0xCA79,0xCA7C,0xCA84,
    0xCA8C,0xCABB,0xCAD1,0xCAD8,0xCADF,0xE698,0xE7C6,0xEA36,0xFF06,0xFF17,0xFF19,0xF850}
if mode == 'controller' then marks = {0xC000,0xC114,0xC162} end
local selected = {}
local instructionPolls = {}
for value in string.gmatch(env('TIMING_INSTRUCTION_POLLS') or '', '[^, ]+') do
    instructionPolls[assert(tonumber(value))] = true
end
local detailCallback
for _,pc in ipairs(marks) do selected[pc] = true end
for value in string.gmatch(env('TIMING_EXTRA_PCS') or '', '[^, ]+') do selected[assert(tonumber(value,16))] = true end
if next(instructionPolls) then
    -- Installed at the input boundary only for the requested physical frames.
    -- Long cold replays retain full execution order without tracing earlier frames.
elseif instructions or resident then
    emu.addMemoryCallback(function(address)
        if address == 0xC000 then inNmi = true; log(address); return end
        if address == 0xC114 then log(address); inNmi = false; return end
        if (not inNmi and (instructions or selected[address])) or (tracePpu and selected[address]) then log(address) end
    end,emu.callbackType.exec,0x8000,0xFFFF)
else
    for pc,_ in pairs(selected) do
        emu.addMemoryCallback(function(address) log(address) end,emu.callbackType.exec,pc,pc)
    end
end
emu.addEventCallback(function()
    if finished then return end
    poll = poll + 1
    if instructionPolls[poll] and not detailCallback then
        detailCallback = emu.addMemoryCallback(function(address) log(address) end,emu.callbackType.exec,0x8000,0xFFFF)
    elseif detailCallback and not instructionPolls[poll] then
        emu.removeMemoryCallback(detailCallback,emu.callbackType.exec,0x8000,0xFFFF)
        detailCallback = nil
    end
    log(0)
    if poll > (last or #input) then finished = true; out:close(); emu.stop(); return end
    local buttons = {}
    local byte = string.byte(input,poll)
    if padFirst and poll >= padFirst and poll <= padLast then byte = padByte end
    for index,name in ipairs(names) do buttons[name] = math.floor(byte/2^(index-1))%2==1 end
    emu.setInput(buttons,0)
    if poll%500 == 0 then out:flush() end
end,emu.eventType.inputPolled)
