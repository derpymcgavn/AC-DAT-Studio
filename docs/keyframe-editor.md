# Keyframe animation

Open **Tools → Keyframe animation → Open keyframe editor**. The editor can use any compatible setup and animation in the current source DATs.

1. Enter a Setup ID. Leave Base animation ID blank to use the setup’s reference pose and set the desired frame count. To start from a clip, enter its animation ID and use **Load setup**. For example, Setup `02000001` and Animation `030007A3` load the male human Warm Hands clip.
2. Click a rigid part in the preview or pick it from the Part list. Move the timeline slider to the desired frame.
3. Shift-drag to move the part in the view plane and set a key. For exact values, enter an XYZ position offset in meters and rotation offset in degrees, then choose **Set key**. Right-drag orbits and scrolling zooms.
4. Use **Play** or scrub to review the interpolation. Use **Keys on this part** to jump between keys and **Remove key** to delete the key at the current frame.
5. Save a project with **Save keys**. Use **Build DAT copies** to bake a new native animation ID into separate DATs. The output’s `animation-binding.json` gives the animation ID, frame range and the rate to enter in a motion table.

Tracks operate in setup space and pose each rigid part independently. The preview stays in place, and a base clip’s root motion and native hooks are retained in the baked record. Motion table and emote bindings are configured separately.
