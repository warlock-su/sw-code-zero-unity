namespace Darkwing.Core
{
    public sealed partial class GameFlow
    {
        private int _mapStage, _mapFlightCount;
        private byte _mapLineBreaks; // $5E, cleared by the preceding world load at $DE58
        private bool _mapNewGame;
        private bool _mapChoiceWalkReturned;
        private bool _mapDirectionYield, _mapRepeatedPrompt;

        private void BeginResidentMap(bool newGame = true)
        {
            _mapLineBreaks = 0;
            _mapNewGame = newGame;
            _mapDirectionYield = _mapRepeatedPrompt = false;
            if (newGame) World.CompletedMask = 0;
            else RecordMapClear(_clearedMission);
            SetPhase(Phase.MapCursor); World.CursorBubble = 0;
            _game.MapTier = World.CompletedCount;
            _game.LoadMapScreen(false); _game.SyncScenePlayer();
            if (newGame) World.CurrentWorld = 0;
            World.StreamId = 7;
            if (World.CompletedCount != 0 && World.CompletedCount != 6) ApplyCompletedBubbles();
            _mapStage = 0; _game.ResidentProcess = StepResidentMap;
        }

        private void ApplyCompletedBubbles()
        {
            for (int i=0;i<3;i++)
                if (!BubbleAvailable(i)) EnemyBehaviors.SetAnim(_game.Objects.Slots[2+i], 0xBD); // $A6DB etc.
        }

        private void ParkCaret()
        {
            var caret = _game.Objects.Slots[1];
            caret.AnimTimer = caret.AnimFrame = 0;
        }

        private int MapTextTick(byte pressed)
        {
            var text = _game.Text;
            bool waiting = text.WaitingForInput;
            bool finalMap = World.CompletedCount == 6;
            bool timed = finalMap && _game.Clock.Stage == MissionClock.Phase.Body;
            int cycles = timed ? ResetResidentTiming.MapTextStep(text, _game.Bank2, _game.NmiCounter, pressed,
                _mapLineBreaks, _game.AudioQueueCanEnqueue) : 0;
            StepText(text, pressed);
            if (finalMap) _mapLineBreaks = (byte)(_mapLineBreaks + text.MapLineBreaksThisTick);
            if (text.WalkRequired)
            {
                // $A392 parks slot 1 before each glyph walk on lines 7 and 8.
                // The page wait at $A402 parks it regardless of the line.
                if (waiting || text.WaitingForInput || (finalMap && _mapLineBreaks is 7 or 8)) ParkCaret();
                _game.ResidentWalk();
                cycles += _game.Oam.WalkCycles;
            }
            if (timed && text.Running) _game.CommitMapFlight(cycles);
            return cycles;
        }

        private void SelectMapBubble()
        {
            int cursor = 2 + World.CursorBubble;
            for (int i = 2; i <= 4; i++)
                if (i != cursor) EnemyBehaviors.SetAnim(_game.Objects.Slots[i], 0x73);
            World.CurrentWorld = World.StreamId = (byte)MissionForBubble(World.CursorBubble);
            if (World.CompletedCount != 6) // $A4EB jumps straight to the walk after selecting the final mission
            {
                var s = _game.Objects.Slots[cursor];
                if (s.AnimNumber != 0xBB) EnemyBehaviors.SetAnim(s, 0xBB);
                ApplyCompletedBubbles();
                if (!BubbleAvailable(World.CursorBubble))
                { World.StreamId = 0x10; EnemyBehaviors.SetAnim(s, 0xC4); } // $A6E6/$A76E selected cleared bubble
            }
            _game.MapCursorBubble = World.CursorBubble;
            _game.ResidentWalk();
            _mapChoiceWalkReturned = true; // resume at $A4F8 after this $F89A yield
        }

        private void StepResidentMap(NesButtons pad)
        {
            byte pressed = ResidentPad(pad);
            PhaseFrames++;
            var text = _game.Text;
            var flight = _game.Objects.Slots[5];
            bool timedMap = World.CompletedCount == 6 && _game.Clock.Stage == MissionClock.Phase.Body;
            bool enteringChooser = _mapStage == 3;
            int flightCycles = _mapStage is 7 or 8 ? ResetResidentTiming.MapFlightStep(_mapStage, _mapFlightCount, flight, pressed,
                _game.Objects.Slots[6].T4B0, _game.Objects.Slots[7].T4B0) : 0;
            switch (_mapStage)
            {
                case 0: // $A1DA
                    _game.ResidentWalk(); _mapStage = 1;
                    if (timedMap) _game.CommitMapFlight(ResetResidentTiming.MapEntryWalk(_game.Oam.WalkCycles));
                    return;
                case 1:
                    if (timedMap) _game.CommitMapFlight(ResetResidentTiming.MapOpenText(62));
                    text.Start(7, true); _mapStage = 2; return;
                case 2: // $A1DD/$A300; its acknowledgement precedes the chooser's own yield
                    int prompt = MapTextTick(pressed);
                    if (!text.Running)
                    {
                        if (timedMap) _game.CommitMapFlight(prompt+(_mapRepeatedPrompt ? 3 : 3+2)+6+49);
                        _mapStage = 3;
                    }
                    return;
                case 3: // resume $A448 after the $A1E4 yield
                    _mapChoiceWalkReturned = false; // entering $A448 directly, not through $A4F8
                    _mapStage = 4;
                    goto case 4;
                case 4:
                    int choice = timedMap ? ResetResidentTiming.FinalMapChoice(enteringChooser, _mapChoiceWalkReturned,
                        _mapDirectionYield, pressed, World.StreamId, _game.AudioQueueCanEnqueue) : 0;
                    if (_mapChoiceWalkReturned) ParkCaret(); // $A4F8 after the previous walk's yield
                    _mapChoiceWalkReturned = _mapDirectionYield = false;
                    if (pressed == 0x80 && World.StreamId != 7)
                    {
                        if (timedMap) _game.CommitMapFlight(ResetResidentTiming.MapOpenText(choice));
                        text.Start(World.StreamId, true); _mapStage = 5; return;
                    }
                    if ((pressed & 0x0F) == 1 || (pressed & 0x0F) == 2)
                    {
                        _game.PlaySfx(0x22);
                        _mapDirectionYield = true;
                        if (timedMap) _game.CommitMapFlight(choice);
                        if (World.CompletedCount != 6)
                            World.CursorBubble = (byte)((World.CursorBubble + ((pressed & 1) != 0 ? 1 : 2)) % 3);
                        return; // $A485/$A4A2 yield; the next iteration seeds the new bubble
                    }
                    if (pressed == 0x80) { if (timedMap) _game.CommitMapFlight(choice); return; }
                    SelectMapBubble();
                    if (timedMap) _game.CommitMapFlight(choice + _game.Oam.WalkCycles);
                    return;
                case 5:
                    int selectedText = MapTextTick(pressed);
                    if (text.Running) return;
                    if (World.StreamId == 0x10)
                    { World.StreamId = 7; text.Start(7, true); _mapStage = 2; return; }
                    World.StreamId = 8; text.Start(8, true); _mapStage = 6;
                    if (World.CompletedCount == 6) _game.CommitMapFlight(ResetResidentTiming.MapConfirmationText(selectedText));
                    return;
                case 6:
                    int confirmation = MapTextTick(pressed);
                    if (text.Running) return;
                    if (pressed != 0x80)
                    {
                        _mapLineBreaks = 0; _mapRepeatedPrompt = true;
                        if (timedMap) _game.CommitMapFlight(ResetResidentTiming.MapOpenText(confirmation+3+2+2+2+3+2+3));
                        World.StreamId = 7; text.Start(7, true); _mapStage = 2; return;
                    } // $A202
                    bool acceptSound = _game.AudioQueueCanEnqueue;
                    _game.PlaySfx(0x3F);
                    for (int i = 2; i <= 4; i++)
                        if (i != 2 + World.CursorBubble) _game.Objects.Slots[i].Active = false;
                    EnemyBehaviors.SetAnim(flight, 0x3B);
                    flight.Active = true; flight.StateLow = 0x80; flight.Flags = 0x90;
                    flight.X = 0xFF; flight.Y = 0x70; flight.XVelFrac = 0; flight.XVelInt = 4;
                    _mapFlightCount = 0;
                    bool flightSound = _game.AudioQueueCanEnqueue;
                    _game.PlaySfx(0x21);
                    _game.ResidentWalk(); _mapStage = 7;
                    if (World.CompletedCount == 6)
                        _game.CommitMapFlight(ResetResidentTiming.MapFlightWalk(
                            ResetResidentTiming.FinalMapAccept(confirmation, acceptSound, flightSound), _game.Oam.WalkCycles));
                    return;
                case 7: // $A24D-$A260
                    ParkCaret(); EnemyBehaviors.IntegrateXNeg(flight);
                    if (++_mapFlightCount < 64) { WalkMapFlight(flightCycles); return; }
                    int w = World.CurrentWorld;
                    EnemyBehaviors.SetAnim(flight, _game.Bank2[0x22EB + w]);
                    flight.Active = true; flight.Flags = 0x90; flight.X = flight.Y = 0;
                    flight.YVelFrac = _game.Bank2[0x22DD + w];
                    flight.XVelFrac = _game.Bank2[0x22E4 + w];
                    flight.YVelInt = 0; flight.XVelInt = 0;
                    _game.Objects.Slots[6].T4B0 = _game.Bank2[0x22F2 + w];
                    _game.Objects.Slots[7].T4B0 = _game.Bank2[0x22F9 + w];
                    WalkMapFlight(flightCycles); _mapStage = 8;
                    return;
                case 8: // $A2AD-$A2D7
                    ParkCaret();
                    if (pressed == 0)
                    {
                        EnemyBehaviors.IntegrateXPos(flight); EnemyBehaviors.IntegrateYRideSlot(flight);
                        if (_game.Objects.Slots[6].T4B0 != 0) _game.Objects.Slots[6].T4B0--;
                        else if (_game.Objects.Slots[7].T4B0 != 0) _game.Objects.Slots[7].T4B0--;
                        else { BeginResidentMission(flightCycles); return; }
                        WalkMapFlight(flightCycles); return;
                    }
                    BeginResidentMission(flightCycles); return;
            }
        }

        private void WalkMapFlight(int cycles)
        {
            _game.ResidentWalk();
            _game.CommitMapFlight(ResetResidentTiming.MapFlightWalk(cycles, _game.Oam.WalkCycles));
        }

        private void BeginResidentMission(int cycles)
        {
            // $A2D7 queues the map exit before returning to either caller. After a victory
            // $D974 queues the flight sound in the same pass.
            bool firstSound = _game.AudioQueueCanEnqueue;
            _game.PlaySound(0xF1);
            if (!_mapNewGame)
            {
                _game.CommitMapFlight(ResetResidentTiming.MapFlightExit(cycles, firstSound, _game.AudioQueueCanEnqueue));
                _game.PlaySfx(0x23); _game.Player.WeaponActive = 0; _game.Objects.ClearSpawnMask();
                _missionLoadStage = -1; _game.ResidentProcess = StepResidentMissionLoad;
                return; // $D983 yield
            }
            _game.ClearObjectRamAndScroll();
            _game.ClearObjectPages();
            _game.FrameParity = 0; World.CompletedCount = 0;
            _game.Player.StateTimer = 0x3C;
            _game.BeginResidentFade(false); _missionLoadStage = 0;
            _game.ResidentProcess = StepResidentMissionLoad;
        }

        private int _missionLoadStage;
        internal bool AwaitingWorldLoad => (_game.ResidentProcess == StepResidentMissionLoad && _missionLoadStage is >= -1 and <= 2)
            || (_game.ResidentProcess == StepResidentMap && !_mapNewGame && _mapStage is 7 or 8)
            || (_game.ResidentProcess == StepResidentMap && World.CompletedCount == 6)
            || (_game.ResidentProcess == StepResidentClear && _clearStage is >= 1 and <= 3)
            || (_game.ResidentProcess == StepResidentEnding && _endingStep is EndingStep.PanelHold or EndingStep.RoadFade or EndingStep.RoadClear or EndingStep.LoadRoad);
        internal bool AwaitingResidentDraw => (_game.ResidentProcess == StepResidentClear && _clearStage is 10 or 11 or 12)
            || (_game.ResidentProcess == StepResidentEnding && _endingStep is EndingStep.StartFade or EndingStep.PanelFade or EndingStep.DrawPanel
                or EndingStep.PanelWalk or EndingStep.OpenText or EndingStep.ReadText);
        private void StepResidentMissionLoad(NesButtons pad)
        {
            ResidentPad(pad);
            switch (_missionLoadStage)
            {
                case -1:
                    _game.CommitMapMissionFadeEntry(World.CurrentWorld);
                    _game.Objects.ClearForSectionLoad();
                    _game.Oam.PrimeShadowCursor(4); // $D989/$D98B precede the map-exit wipe.
                    _game.Oam.HideShadowFromCursor();
                    _game.BeginResidentFade(false); _missionLoadStage = 0; return;
                case 0:
                    if (!_game.TickWorldLoadFade()) return;
                    // $C248 keeps the map sprites throughout the fade. $C24B/$C24E
                    // clear the object slots and shadow OAM before the $C251 yield.
                    _game.Objects.ClearForSectionLoad();
                    _game.Oam.HideShadow();
                    _missionLoadStage = 1;
                    return;
                case 1:
                    _game.CommitWorldLoadYield();
                    _missionLoadStage = 2; return;
                case 2:
                    _game.BeginSceneLoad(_decoder, World.CurrentWorld); _missionLoadStage = 3; return;
                case 3:
                    if (!_game.TickSceneLoad()) return;
                    _game.CompleteMissionEntry();
                    if (_mapNewGame) _game.InitializeNewGamePanel();
                    else _game.RequestEntryReturnToTail(); // $D990 JSR $C8B5, $D993 RTS → $CA43
                    _game.WorldRunning = true; _game.MapScreen = _game.MapChooser = false;
                    _game.Oam.HudActive = true;
                    SetPhase(Phase.Mission); _game.ResidentProcess = null;
                    return;
            }
        }
    }
}
