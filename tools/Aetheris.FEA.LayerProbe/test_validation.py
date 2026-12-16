"""Fast checks. Synthetic readings here only exercise CSV handling."""
import tempfile
import unittest
from pathlib import Path
from formed_reference import mesh
from validation import bench


class ValidationTests(unittest.TestCase):
    def test_transfer_and_load_moment(self):
        for channel in [True,False]:
            nodes,elements,fixed,load = mesh(channel,2,2)
            positions = {i:p for p,i in nodes.items()}
            self.assertAlmostEqual(-10,sum(load.values()))
            self.assertAlmostEqual(-300 if channel else -200,
                                   sum(positions[i][1]*p for i,p in load.items()))
            self.assertAlmostEqual(-27.5,-sum(positions[i][0]*p for i,p in load.items()))
            self.assertTrue(all(positions[i][1]==0 if channel else positions[i][0]==80 for i in fixed))
            self.assertTrue(all(len(set(element))==20 for element in elements))
            # Panel, bend and flange must share every interface node.
            for edge in ([0,100] if channel else [0]):
                for y in [0,10,20,30,40]:
                    for z in [-.75,0,.75]:
                        node = nodes[edge,y,z]
                        self.assertGreaterEqual(sum(node in element for element in elements),2)

    def test_paired_bench_readings(self):
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder)/"readings.csv"
            header = "trial,delta_force_N,baseline_mm,loaded_mm,returned_mm\n"
            row = "a,2,0.2,0.6,0.21\n"
            path.write_text(header+row)
            result, = bench(path,.2)
            self.assertAlmostEqual(0,result["error_percent"])
            self.assertAlmostEqual(.01,result["return_offset_mm"])
            for bad in ("", row+row, row.replace("0.6","nan"), row.replace("0.6","0.1")):
                path.write_text(header+bad)
                with self.assertRaises(ValueError):
                    list(bench(path,.2))


if __name__ == "__main__":
    unittest.main()
