"""Check native text registrations, translations and C# fallback formats offline."""
import re
from collections import Counter
from pathlib import Path
import xml.etree.ElementTree as ET
ROOT = Path(__file__).resolve().parents[1]
LANGS = {'en':'English', 'zh':'Simplified Chinese', 'zhTW':'Traditional Chinese', 'ja':'Japanese', 'ru':'Russian'}

def contract(text):
    return Counter(re.findall(r'\{\d+(?::[^{}]*)?\}|\d+(?:\.\d+)?%?', text))

def check():
    paths = [e.get('file') for e in ET.parse(ROOT/'filelist.xml').findall('Text')]
    assert sorted(paths) == sorted('%ModDir%/Localization/'+p.name for p in (ROOT/'Localization').glob('*.xml'))
    translations = {}
    for code,lang in LANGS.items():
        table = {}
        for section,size in [('Crew',55), ('Equipment',10), ('UI',111)]:
            root = ET.parse(ROOT/'Localization'/f'{section}.{code}.xml').getroot()
            assert root.get('language') == lang and len(root) == size, (code,section)
            for node in root:
                key = node.tag.lower()
                assert key not in table and node.text and node.text.strip() and not len(node), (lang,key)
                assert '\ufffd' not in node.text and not re.search('[{}]',re.sub(r'\{\d+(?::[^{}]*)?\}', '', node.text)), (lang,key)
                table[key] = node.text
        translations[code] = table
    english = translations['en']
    for code,table in translations.items():
        assert table.keys() == english.keys(), code
        for key,value in table.items():
            assert contract(value) == contract(english[key]), (code,key,english[key],value)
    code = '\n'.join(p.read_text('utf-8-sig') for p in (ROOT/'src').rglob('*.cs'))
    calls = re.findall(r'\bL\("(ptc\.ui\.\w+)", "([^"]+)"\)',code)
    assert {k for k,v in calls} == {k for k in english if k.startswith('ptc.ui.')}
    assert all(english[k] == v for k,v in calls)
    print(f'PASS {len(translations)} languages, {len(english)} keys per language, {len(calls)} runtime lookups, numeric and format parity')
if __name__ == '__main__':check()
