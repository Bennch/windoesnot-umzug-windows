#!/usr/bin/env python3
"""Validate the application's English/German resource key contract."""
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET

root = Path(__file__).resolve().parents[1]
localization = root / "src/Igloo.App/Localization"
key_attr = "{http://schemas.microsoft.com/winfx/2006/xaml}Key"
resources = {}
for language in ("en", "de"):
    path = localization / f"Strings.{language}.xaml"
    document = ET.parse(path)
    keys = [element.attrib[key_attr] for element in document.getroot().iter() if key_attr in element.attrib]
    duplicates = sorted(key for key in set(keys) if keys.count(key) > 1)
    if duplicates:
        raise SystemExit(f"{path}: duplicate resource keys: {', '.join(duplicates)}")
    resources[language] = set(keys)

if resources["en"] != resources["de"]:
    missing_de = sorted(resources["en"] - resources["de"])
    missing_en = sorted(resources["de"] - resources["en"])
    raise SystemExit(f"resource key mismatch: missing in de={missing_de}; missing in en={missing_en}")

referenced = set()
for path in (root / "src/Igloo.App/ViewModels").glob("*.cs"):
    referenced.update(re.findall(r'\bT\("([A-Za-z0-9_.-]+)"\)', path.read_text(encoding="utf-8")))
missing = sorted(referenced - resources["en"])
if missing:
    raise SystemExit(f"ViewModel references without localized resources: {', '.join(missing)}")
print(f"OK: {len(resources['en'])} matching en/de keys; {len(referenced)} ViewModel resource references resolve.")
