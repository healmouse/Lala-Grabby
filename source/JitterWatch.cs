using System;
using System.Collections.Generic;
using System.Numerics;
using FFXIVClientStructs.Havok.Animation.Rig;

namespace GrabbySlappy;

// (Debug logging on) fingers shaking: each posed character's fingers, against their own hand, watched frame to frame as
// we leave them. Going back and forth (a move one way, then back the other way, over and over) is logged now and then
// with what posed that character this frame - to find which part of the plugin fights which.
public sealed partial class Plugin {
    private sealed class FingerTrack {
        public readonly Vector3[] Last = new Vector3[6], Move = new Vector3[6];
        public readonly bool[] Known = new bool[6];
        public int Frames, Flips, FrozenFrames, FrozenAfterOthers, Cancelled;
        public float Size;
        public string Posed = string.Empty;
    }

    private readonly Dictionary<nint, FingerTrack> fingerTracks = new();
    private DateTime fingerTracksSaidAt = DateTime.UtcNow;
    private static int frozenStartsNow;   // (this frame: bones put back as the game had them, its pose not renewed)
    private static int frozenAfterOthersNow;   // (the same, the bone changed after us last frame - Customize+ & co)

    private static readonly string[] WatchedFingers = { "j_hito_b", "j_naka_b", "j_oya_b" };

    /// <summary>End of the bone update: the fingers of everyone posed, against their hands.</summary>
    private unsafe void WatchFingers() {
        var frozen = frozenStartsNow;
        var frozenAfter = frozenAfterOthersNow;
        frozenStartsNow = frozenAfterOthersNow = 0;
        if(!LoggingOn) { if(fingerTracks.Count > 0) fingerTracks.Clear(); return; }
        var seen = new HashSet<nint>();
        foreach(var actor in deltaActors) {
            if(!seen.Add(actor) || !ObjectAlive(actor)) continue;
            var pose = Pose(actor, out _);
            if(pose == null) continue;
            var body = HandBody(actor);
            if(!fingerTracks.TryGetValue(actor, out var track)) fingerTracks[actor] = track = new FingerTrack();
            track.Frames++;
            if(frozen > 0) track.FrozenFrames++;
            if(frozenAfter > 0) track.FrozenAfterOthers++;
            if(leashCancelled.Contains(actor)) track.Cancelled++;
            var posed = (handsPosedNow.ContainsKey(actor) ? "hands " : "") + (leashFistPosed.ContainsKey((actor, 0)) || leashFistPosed.ContainsKey((actor, 1)) ? "leash-fists " : "") +
                (phoneWeight.ContainsKey(actor) ? "phone " : "") + (carryWeight.ContainsKey(actor) ? "carrying " : "");
            if(posed.Length > 0) track.Posed = posed;
            for(var side = 0; side < 2; side++) {
                if(!Read(pose, BoneIndex(body, pose, $"j_te_{SideName[side]}"), out var wrist, out var wristTurn)) continue;
                var undo = Quaternion.Inverse(wristTurn);
                for(var f = 0; f < WatchedFingers.Length; f++) {
                    var k = side * WatchedFingers.Length + f;
                    if(!Read(pose, BoneIndex(body, pose, $"{WatchedFingers[f]}_{SideName[side]}"), out var at, out _)) { track.Known[k] = false; continue; }
                    var local = Vector3.Transform(at - wrist, undo);
                    if(track.Known[k]) {
                        var move = local - track.Last[k];
                        // (back the way it just came, both moves more than half a millimetre)
                        if(move.Length() > 0.0005f && track.Move[k].Length() > 0.0005f && Vector3.Dot(move, track.Move[k]) < 0) {
                            track.Flips++;
                            track.Size += move.Length();
                        }
                        track.Move[k] = move;
                    }
                    track.Last[k] = local;
                    track.Known[k] = true;
                }
            }
        }
        if((DateTime.UtcNow - fingerTracksSaidAt).TotalSeconds < 3) return;
        fingerTracksSaidAt = DateTime.UtcNow;
        foreach(var (actor, track) in fingerTracks) {
            // (shaking: fingers reversing more often than every other frame - a hand slid about reverses now and then)
            if(track.Frames > 30 && track.Flips > track.Frames / 2)
                Log.Warning($"[fingers] shaking on {NameOf(actor)}: {track.Flips} reversals in {track.Frames} frames, {track.Size / Math.Max(track.Flips, 1) * 1000:0.0} mm each - posed by: {track.Posed.Trim()}; " +
                    $"frames with a frozen start {track.FrozenFrames} (changed after us {track.FrozenAfterOthers}), arm C+ undone by the leash {track.Cancelled}, C+ measured {(BodyFor(actor).LocalDelta != null)}");
        }
        fingerTracks.Clear();
    }
}
