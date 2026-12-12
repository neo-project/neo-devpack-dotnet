import json
import os
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import compare_baselines
from compare_baselines import ROOTS, base_measurements, compare, head_measurements

COMPILER = 'tests/Neo.Compiler.CSharp.UnitTests/GasBaselines'
FRAMEWORK = 'tests/Neo.SmartContract.Framework.UnitTests/GasBaselines'
TEMPLATE = 'tests/Neo.SmartContract.Template.UnitTests/GasBaselines'
TEMPLATE_ID = 'Neo.SmartContract.Template.UnitTests.templates.neocontractnep17.Nep17ContractTests.TestMintAndBurn#1'
FRAMEWORK_ID = 'Neo.SmartContract.Framework.UnitTests.HelperTest.Test_Abs#1'


class FakeRepository:
	"""Answers the `git ls-tree` and `git show` calls made for a base revision."""

	def __init__(self, files):
		self.files = files

	def __call__(self, *args):
		if args[0] == 'ls-tree':
			root = args[-1]
			names = [name for name in self.files if name.startswith(root + '/')]
			return ''.join(name + '\0' for name in names).encode('utf-8')
		if args[0] == 'show':
			return self.files[args[1].split(':', 1)[1]].encode('utf-8')
		raise AssertionError(args)


class CompareBaselinesTests(unittest.TestCase):
	def test_roots_include_every_managed_test_project(self):
		self.assertEqual({COMPILER, FRAMEWORK, TEMPLATE}, set(ROOTS))

	def test_base_revision_includes_template(self):
		repository = FakeRepository({
			f'{TEMPLATE}/Neo.SmartContract.Template.UnitTests/Nep17ContractTests.json': json.dumps({TEMPLATE_ID: 506982}),
			f'{FRAMEWORK}/Neo.SmartContract.Framework.UnitTests/HelperTest.json': json.dumps({FRAMEWORK_ID: 10}),
			f'{TEMPLATE}/Neo.SmartContract.Template.UnitTests/README.md': 'ignored',
		})
		with patch.object(compare_baselines, 'git', repository):
			self.assertEqual({TEMPLATE_ID: 506982, FRAMEWORK_ID: 10}, base_measurements('base'))

	def test_head_revision_includes_template(self):
		with tempfile.TemporaryDirectory() as directory:
			for root, entries in ((TEMPLATE, {TEMPLATE_ID: 506982}), (FRAMEWORK, {FRAMEWORK_ID: 10})):
				folder = Path(directory, root, 'Assembly')
				folder.mkdir(parents=True)
				(folder / 'Class.json').write_text(json.dumps(entries), encoding='utf-8')

			previous = os.getcwd()
			os.chdir(directory)
			try:
				head = head_measurements()
			finally:
				os.chdir(previous)

		self.assertEqual({TEMPLATE_ID: 506982, FRAMEWORK_ID: 10}, head)

	def test_first_migration_reports_template_as_added(self):
		base = {FRAMEWORK_ID: 10}
		head = {FRAMEWORK_ID: 10, TEMPLATE_ID: 506982}

		rows = compare(base, head)

		self.assertEqual([{'test': TEMPLATE_ID, 'base': None, 'head': 506982, 'status': 'added', 'delta': 506982}], rows)

	def test_template_increase_and_decrease_are_reported(self):
		self.assertEqual('increased', compare({TEMPLATE_ID: 1}, {TEMPLATE_ID: 2})[0]['status'])
		self.assertEqual('decreased', compare({TEMPLATE_ID: 2}, {TEMPLATE_ID: 1})[0]['status'])

	def test_assemblies_keep_separate_identifiers(self):
		repository = FakeRepository({
			f'{TEMPLATE}/A/Nep17ContractTests.json': json.dumps({TEMPLATE_ID: 1}),
			f'{FRAMEWORK}/B/HelperTest.json': json.dumps({FRAMEWORK_ID: 2}),
		})
		with patch.object(compare_baselines, 'git', repository):
			base = base_measurements('base')

		self.assertEqual(2, len(base))
		self.assertEqual([], compare(base, dict(base)))


if __name__ == '__main__':
	unittest.main()
