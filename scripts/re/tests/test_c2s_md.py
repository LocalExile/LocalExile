import runpy
from pathlib import Path
import unittest


integer_fields = runpy.run_path(str(Path(__file__).resolve().parents[1] / "c2s_md.py"))["integer_fields"]


class PacketConstantTests(unittest.TestCase):
    def test_only_member_fields_belong_to_each_type(self):
        source = '''
            record struct Header(int Id);
            class Packet {
                class Nested {
                    const string Close = "}";
                    const int Length = 9;
                }
                /* } const int Length = 42; */
                const string Example = """const int Length = 10; {""";
                const int Length = 5;
                void Read() { const int Length = 7; }
            }
            struct Next { const int Length = Packet.Length; }
        '''
        self.assertEqual(dict(integer_fields(source)), {
            "Nested.Length": "9", "Packet.Length": "5", "Next.Length": "Packet.Length",
        })
