# Mara: hands, feet and neck

Outcome: success. Pipeline steps `neck.py`, `rebind.py`, `graft.py`, `graftskin.py` in `demos/mara/pipeline/body`, run by `seat.sh`.

- **Neck.** The splice lined up the two neck stumps and discarded the head position measured from the photos, which put the chin 2.6 units
  lower. The body now moves 3.4 up and 1.5 forward, and the neck is re-solved for least bending. Face, eyes and hair do not move; hair roots
  at the nape follow the skin.
- **Reference pose.** The photo fit left the forearm turned 75 degrees and the thumb curled over. Blending joints across that rotation
  folded the wrist. The reference pose now has open hands and near-neutral forearms.
- **Hands and feet.** Taken from Antonia Polygon 1.2 (CC BY 3.0). Each finger bone is fitted to Mara's own joints, so the skeleton and pose
  format are unchanged. The cuff is wrapped onto her forearm or shin by ray casting over 8 units, then the rims are stitched. One
  Catmull-Clark step. Joint weights at the rim are Mara's own.
- **Poses.** `touch.py` measures how far hands sink into the body. Relaxed went from 8.1 to 1.0, hands on hips from 14.6 to 0.4,
  sitting from 3.0 to 0.6; the other five are clear.

The body mesh is 71,500 points and 137,000 triangles. Checked by rendering the page in a software browser, in five of the eight poses.
Not measured: frame rate on a GPU, and slider poses.
