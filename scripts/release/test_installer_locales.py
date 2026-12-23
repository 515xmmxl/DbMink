"""Ensure Inno Setup localization files are self-contained in the repository."""
import pathlib
import re
import unittest

ROOT = pathlib.Path(__file__).resolve().parents[2]
ISS = ROOT / "packaging" / "windows" / "DbMink.iss"


class InstallerLocaleTests(unittest.TestCase):
    def _iss_text(self):
        return ISS.read_text(encoding="utf-8-sig").replace("\r\n", "\n")

    def test_chinese_language_is_repo_bundled_not_compiler_unofficial(self):
        text = self._iss_text()
        m = re.search(r'Name:\s*"chinesesimplified"\s*;\s*MessagesFile:\s*"([^"]+)"', text, re.I)
        self.assertIsNotNone(m, "DbMink.iss must declare chinesesimplified in [Languages]")
        rel = m.group(1)
        self.assertFalse(rel.startswith("compiler:"), "Unofficial Chinese locale is not installed by Inno Setup; bundle it in the repository")
        target = (ISS.parent / rel).resolve()
        self.assertTrue(target.is_file(), f"bundled locale file missing next to .iss: {target}")

    def test_bundled_chinese_locale_is_utf8_bom_and_has_required_strings(self):
        target = ISS.parent / "ChineseSimplified.isl"
        raw = target.read_bytes()
        self.assertTrue(raw.startswith(b"\xef\xbb\xbf"), "Chinese .isl must be UTF-8 with BOM so ISCC never misdecodes as ANSI")
        text = raw.decode("utf-8-sig").replace("\r\n", "\n")
        self.assertIn("LanguageID=$0804", text)
        self.assertIn("LanguageCodePage=936", text)
        for expected in (
            "SetupWindowTitle=安装 - %1",
            "UninstallAppTitle=卸载",
            "ButtonCancel=取消",
            "ButtonNext=",
        ):
            self.assertIn(expected, text)
        # 每个节头独占一行，[Messages] 键数完整且关键界面文本非空（个别消息如 BeveledLabel 官方本就留空）
        for header in ("[LangOptions]", "[Messages]", "[CustomMessages]"):
            self.assertIn("\n" + header + "\n", "\n" + text)
        messages_block = re.search(r"^\[Messages\]\n(.*?)(?=^\[|\Z)", text, re.S | re.M)
        self.assertIsNotNone(messages_block)
        pairs = dict(line.split("=", 1) for line in messages_block.group(1).splitlines() if "=" in line)
        self.assertEqual(len(pairs), 281)
        for key in ("SetupWindowTitle", "UninstallAppFullTitle", "ButtonNext", "ButtonCancel", "WizardSelectDir", "WizardSelectTasks"):
            self.assertTrue(pairs.get(key, "").strip(), f"{key} must have a non-empty Chinese translation")
        self.assertIn("CreateDesktopIcon=", text)
        self.assertIn("LaunchProgram=运行 %1", text)


if __name__ == "__main__":
    unittest.main()
