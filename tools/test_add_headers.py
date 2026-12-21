"""Run: python3 -I tools/test_add_headers.py"""
import importlib.util
import os
import shutil
import tempfile
import unittest

_spec = importlib.util.spec_from_file_location(
    'add_headers', os.path.join(os.path.dirname(os.path.abspath(__file__)), 'add-headers.py'))
ah = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(ah)

SL = '// ' + ah.NOTE
CSS = '/* ' + ah.NOTE + ' */'
HTML = '<!-- ' + ah.NOTE + ' -->'


class AddHeaders(unittest.TestCase):
    def setUp(self):
        self.repo = tempfile.mkdtemp()

    def tearDown(self):
        shutil.rmtree(self.repo)

    def put(self, rel, text):
        full = os.path.join(self.repo, rel)
        os.makedirs(os.path.dirname(full), exist_ok=True)
        with open(full, 'w', encoding='utf-8', newline='') as f:
            f.write(text)

    def get(self, rel):
        with open(os.path.join(self.repo, rel), encoding='utf-8', newline='') as f:
            return f.read()

    def test_each_kind(self):
        self.put('src/A/X.cs', 'namespace A;\n')
        self.put('src/w/app.js', '"use strict";\n')
        self.put('tests/t.mjs', 'import x from "y";\n')
        self.put('src/w/app.css', ':root {}\n')
        self.put('src/w/index.html', '<!doctype html>\n<html></html>\n')
        self.assertEqual(sorted(ah.run(self.repo)),
                         ['src/A/X.cs', 'src/w/app.css', 'src/w/app.js', 'src/w/index.html', 'tests/t.mjs'])
        self.assertEqual(self.get('src/A/X.cs'), SL + '\n\nnamespace A;\n')
        self.assertEqual(self.get('src/w/app.js'), SL + '\n\n"use strict";\n')
        self.assertEqual(self.get('tests/t.mjs'), SL + '\n\nimport x from "y";\n')
        self.assertEqual(self.get('src/w/app.css'), CSS + '\n\n:root {}\n')
        self.assertEqual(self.get('src/w/index.html'), '<!doctype html>\n' + HTML + '\n<html></html>\n')

    def test_shebang_stays_first(self):
        self.put('src/run.mjs', '#!/usr/bin/env node\nconsole.log(1);\n')
        ah.run(self.repo)
        self.assertEqual(self.get('src/run.mjs'), '#!/usr/bin/env node\n' + SL + '\n\nconsole.log(1);\n')

    def test_second_run_changes_nothing(self):
        self.put('src/A/X.cs', 'namespace A;\n')
        self.put('src/index.html', '<!DOCTYPE html>\n<html/>\n')
        ah.run(self.repo)
        before = (self.get('src/A/X.cs'), self.get('src/index.html'))
        self.assertEqual(ah.run(self.repo), [])
        self.assertEqual(ah.run(self.repo, check=True), [])
        self.assertEqual((self.get('src/A/X.cs'), self.get('src/index.html')), before)

    def test_check_lists_but_does_not_write(self):
        self.put('src/A/X.cs', 'namespace A;\n')
        self.assertEqual(ah.run(self.repo, check=True), ['src/A/X.cs'])
        self.assertEqual(self.get('src/A/X.cs'), 'namespace A;\n')

    def test_keeps_bom_and_crlf(self):
        self.put('src/X.cs', '﻿using System;\r\n')
        self.put('src/i.html', '<!doctype html>\r\n<html/>\r\n')
        ah.run(self.repo)
        self.assertEqual(self.get('src/X.cs'), '﻿' + SL + '\r\n\r\nusing System;\r\n')
        self.assertEqual(self.get('src/i.html'), '<!doctype html>\r\n' + HTML + '\r\n<html/>\r\n')

    def test_skips_generated_build_output_and_other_files(self):
        for rel in ('src/A/obj/G.cs', 'src/A/bin/w/app.js', 'tests/T/TestResults/G.cs', 'src/n/node_modules/m.js',
                    'src/A/R.Designer.cs', 'src/A/V.g.cs', 'src/A/V.g.i.cs', 'src/A/x.json', 'src/A/p.png',
                    'tools/t.mjs', 'docs/D.cs'):
            self.put(rel, 'x\n')
        self.assertEqual(ah.run(self.repo), [])


if __name__ == '__main__':
    unittest.main()
