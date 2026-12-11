"""Generate Jint/Native/Intl/Data/MetaZoneData.Data.cs, CLDR's English time zone names, from CLDR 48.2.

Usage, from the repository root:
    python3 tools/cldr-metazones/generate.py [--cache DIRECTORY] [--check]

Downloads the five CLDR files pinned below from the release-48-2 tag, checks each against its SHA-256 (a file that does
not match fails the run: find out why it changed before updating its pin), and writes the C# file. --check writes
nothing and exits 1 if the committed file is not what the pinned data generates. To move to a later CLDR release,
change TAG, VERSION and the five pins together, then regenerate; never edit the C# file by hand.

What is extracted, as ICU reads it for the en locale (en-US is en's default content, and en inherits from root):
- Every CLDR time zone (common/bcp47/timezone.xml), keyed by its IANA name, and every alias CLDR lists for it.
- Each zone's metazone history (common/supplemental/metaZones.xml <metazoneInfo>): the metazone that names an instant
  is the one in use then, so America/Chihuahua before 30 October 2022 is Mexican Pacific Time.
- The en long and short, generic, standard and daylight names of each metazone and of each zone that has names of its
  own (common/main/en.xml and root.xml <timeZoneNames>), as CLDR writes them, empty where CLDR has none.
- Each zone's generic location name, ICU's last resort for a generic name: en's regionFormat ("{0} Time") with the
  zone's country, when the zone is its country's only one or its primary zone (<primaryZones>), else with the zone's
  exemplar city (en's or root's <exemplarCity>, else the last part of the CLDR identifier). A zone's country is its
  territory in common/supplemental/windowsZones.xml, else the first two letters of its BCP 47 identifier.
- The Windows zone identifiers (windowsZones.xml), each mapped to the zone its territory 001 row names, so a host
  zone .NET Framework knows only by its Windows identifier is named as that zone.
"""
import argparse
import datetime
import hashlib
import pathlib
import sys
import tempfile
import urllib.request
import xml.etree.ElementTree as ET

TAG = 'release-48-2'
VERSION = '48.2'
PINS = {
    'common/bcp47/timezone.xml': '54ce7d9f1d385101e24356df7d48ae62cf2acc4421378da60a4007d2488c1aad',
    'common/supplemental/metaZones.xml': '3c77661c4af8067b5c384590e8032b040bf3725b24cc51428b8eac01f0f69545',
    'common/supplemental/windowsZones.xml': '9cf3db6a31fb382fee21b70be6feba1e82766b0fcd06e6261fb7936a73e537ff',
    'common/main/root.xml': 'f69ab139130793ab721b6d1be8c1385b9a051e0b7c5893615533bcfa7bab0448',
    'common/main/en.xml': '67607f4c9cf57157e70564987d8ae92a9ddcd73c00a2f1cd6abf79524a969cbd',
}
OUTPUT = pathlib.Path('Jint/Native/Intl/Data/MetaZoneData.Data.cs')
NAME_FIELDS = [('long', 'standard'), ('long', 'daylight'), ('long', 'generic'),
               ('short', 'standard'), ('short', 'daylight'), ('short', 'generic')]


def load(path, cache):
    target = cache / path.replace('/', '_')
    if not target.exists() or hashlib.sha256(target.read_bytes()).hexdigest() != PINS[path]:
        url = f'https://raw.githubusercontent.com/unicode-org/cldr/{TAG}/{path}'
        with urllib.request.urlopen(url, timeout=60) as response:
            data = response.read()
        digest = hashlib.sha256(data).hexdigest()
        if digest != PINS[path]:
            sys.exit(f'{url}: SHA-256 {digest}, pinned {PINS[path]}')
        target.write_bytes(data)
    return ET.parse(target).getroot()


def plain(elements):
    """CLDR's elements without an alt variant, which ICU's en data does not use."""
    return [e for e in elements if e.get('alt') is None]


def epoch_seconds(text):
    moment = datetime.datetime.strptime(text, '%Y-%m-%d %H:%M').replace(tzinfo=datetime.timezone.utc)
    return int(moment.timestamp())


def literal(value):
    if value is None:
        return 'null'
    return '"' + value.replace('\\', '\\\\').replace('"', '\\"') + '"'


def generate(cache):
    bcp47 = load('common/bcp47/timezone.xml', cache)
    meta = load('common/supplemental/metaZones.xml', cache)
    windows = load('common/supplemental/windowsZones.xml', cache)
    root = load('common/main/root.xml', cache)
    en = load('common/main/en.xml', cache)
    problems = []

    # The zones: each BCP 47 type's first alias is CLDR's identifier, its iana attribute the IANA name it has now.
    cldr_to_iana, aliases, bcp47_country = {}, {}, {}
    types = list(bcp47.find("keyword/key[@name='tz']"))
    preferred = {t.get('name'): t for t in types}
    for t in types:
        if t.get('name') == 'unk' or not t.get('alias'):
            continue
        names = t.get('alias').split()
        if t.get('deprecated') == 'true':
            target = preferred.get(t.get('preferred'))
            if target is None or not target.get('alias'):
                continue
            canonical = target.get('alias').split()[0]
            aliases.update({name: canonical for name in names})
            continue
        cldr_to_iana[names[0]] = t.get('iana') or names[0]
        bcp47_country[names[0]] = t.get('name')[:2].upper()
        aliases.update({name: names[0] for name in names[1:]})

    # Metazone history, as half-open spans from one change to the next: (from, metazone), null where none applies.
    history = {}
    for zone in meta.find('metaZones/metazoneInfo'):
        spans = []
        for use in zone.findall('usesMetazone'):
            start = epoch_seconds(use.get('from')) if use.get('from') else None
            if spans and start != spans[-1][2]:
                spans.append((spans[-1][2], None, start))
            elif not spans and start is not None:
                spans.append((None, None, start))
            spans.append((start, use.get('mzone'), epoch_seconds(use.get('to')) if use.get('to') else None))
        if spans[-1][2] is not None:
            spans.append((spans[-1][2], None, None))
        history[zone.get('type')] = [(start, metazone) for start, metazone, _ in spans]
    for zone in history:
        if zone not in cldr_to_iana:
            problems.append(f'metaZones.xml names {zone}, which timezone.xml does not have as a zone')
    primary_zones = {p.get('iso3166'): p.text for p in meta.find('primaryZones')}

    # en's names, over root's.
    exemplar_cities, zone_names, metazone_names, region_format = {}, {}, {}, None
    for ldml in (root, en):
        names = ldml.find('dates/timeZoneNames')
        for zone in names.findall('zone'):
            for city in plain(zone.findall('exemplarCity')):
                exemplar_cities[zone.get('type')] = city.text
            fields = zone_names.setdefault(zone.get('type'), {})
            for width, kind in NAME_FIELDS:
                for name in plain(zone.findall(f'{width}/{kind}')):
                    fields[(width, kind)] = name.text
        for metazone in names.findall('metazone'):
            fields = metazone_names.setdefault(metazone.get('type'), {})
            for width, kind in NAME_FIELDS:
                for name in plain(metazone.findall(f'{width}/{kind}')):
                    fields[(width, kind)] = name.text
        for element in names.findall('regionFormat'):
            if element.get('type') is None:
                region_format = element.text
    zone_names = {zone: fields for zone, fields in zone_names.items() if fields}
    territories = {t.get('type'): t.text for t in plain(en.findall('localeDisplayNames/territories/territory'))}

    # Countries: windowsZones.xml's territory, else the BCP 47 identifier's region.
    country, windows_zones = {}, {}
    for row in windows.iter('mapZone'):
        zones = row.get('type').split()
        if row.get('territory') == '001':
            windows_zones[row.get('other')] = zones[0]
        elif row.get('territory') != 'ZZ':
            for zone in zones:
                country[zone] = row.get('territory')
    for zone in cldr_to_iana:
        if zone not in country and not zone.startswith('Etc/') and bcp47_country[zone] in territories:
            country[zone] = bcp47_country[zone]
    for zone, region in country.items():
        if zone not in cldr_to_iana:
            problems.append(f'windowsZones.xml names {zone}, which timezone.xml does not have as a zone')
        elif region not in territories:
            problems.append(f'{zone}: en has no name for its territory {region}')
    zones_in = {}
    for zone, region in country.items():
        zones_in[region] = zones_in.get(region, 0) + 1

    def location(zone):
        if zone not in country:
            return None
        region = country[zone]
        if zones_in[region] == 1 or primary_zones.get(region) == zone:
            return region_format.replace('{0}', territories[region])
        city = exemplar_cities.get(zone) or zone.rsplit('/', 1)[-1].replace('_', ' ')
        return region_format.replace('{0}', city)

    for zone, target in windows_zones.items():
        if target not in cldr_to_iana:
            problems.append(f'Windows zone {zone} maps to {target}, which timezone.xml does not have as a zone')
    if problems:
        sys.exit('\n'.join(problems))

    def names_literal(fields):
        return 'new(' + ', '.join(literal(fields.get(f)) for f in NAME_FIELDS) + ')'

    def zone_entry(zone):
        spans = history.get(zone, [(None, None)])
        args = [literal(location(zone)), literal(spans[0][1])]
        if len(spans) > 1:
            args.append('[' + ', '.join(f'new({start}, {literal(m)})' for start, m in spans[1:]) + ']')
        return f'new({", ".join(args)})'

    iana_aliases = {}
    for name, target in aliases.items():
        iana = cldr_to_iana[target]
        if name.lower() != iana.lower():
            iana_aliases[name] = iana
    for cldr_id, iana in cldr_to_iana.items():
        if cldr_id != iana:
            iana_aliases[cldr_id] = iana

    out = []
    out.append(f'''// Generated from CLDR {VERSION} (https://github.com/unicode-org/cldr/releases/tag/{TAG}) by
// tools/cldr-metazones/generate.py; do not edit - run it again, from the repository root. Its inputs, at {TAG}:
''')
    for path, digest in PINS.items():
        out.append(f'//   {path}, SHA-256 {digest}\n')
    out.append(f'''// The script's docstring says what is read from each.
// Unicode License v3 (CREDITS.txt). The data is CLDR's own: update it from a later release, not entry by entry.

namespace Jint.Native.Intl.Data;

internal static partial class MetaZoneData
{{
    internal const string CldrVersion = "{VERSION}";

    // Each CLDR zone by its IANA name: its generic location name, then its metazone history - the metazone in use until
    // the first change, and each change as the Unix time it takes effect from (null: no metazone).
    private static readonly Dictionary<string, Zone> Zones = new({len(cldr_to_iana)}, StringComparer.OrdinalIgnoreCase)
    {{
''')
    for cldr_id, iana in sorted(cldr_to_iana.items(), key=lambda item: item[1]):
        out.append(f'        [{literal(iana)}] = {zone_entry(cldr_id)},\n')
    out.append(f'''    }};

    // Every other name CLDR gives a zone - its former names, and its CLDR identifier where that is not its IANA name - by
    // that zone's IANA name.
    private static readonly Dictionary<string, string> Aliases = new({len(iana_aliases)}, StringComparer.OrdinalIgnoreCase)
    {{
''')
    for name, iana in sorted(iana_aliases.items()):
        out.append(f'        [{literal(name)}] = {literal(iana)},\n')
    out.append(f'''    }};

    // Each Windows zone identifier by the IANA name of the zone its territory 001 row names.
    private static readonly Dictionary<string, string> WindowsZones = new({len(windows_zones)}, StringComparer.OrdinalIgnoreCase)
    {{
''')
    for name, zone in sorted(windows_zones.items()):
        out.append(f'        [{literal(name)}] = {literal(cldr_to_iana[zone])},\n')
    out.append(f'''    }};

    // en's names of each metazone: long standard, daylight and generic, then short ones; null where CLDR has none.
    private static readonly Dictionary<string, MetaZoneNames> MetaZoneNamesById = new({len(metazone_names)}, StringComparer.Ordinal)
    {{
''')
    for metazone, fields in sorted(metazone_names.items()):
        out.append(f'        [{literal(metazone)}] = {names_literal(fields)},\n')
    out.append(f'''    }};

    // en's and root's names of the zones CLDR names themselves, in the same order; they win over their metazone's.
    private static readonly Dictionary<string, MetaZoneNames> ZoneNames = new({len(zone_names)}, StringComparer.OrdinalIgnoreCase)
    {{
''')
    for zone, fields in sorted(zone_names.items(), key=lambda item: cldr_to_iana[item[0]]):
        out.append(f'        [{literal(cldr_to_iana[zone])}] = {names_literal(fields)},\n')
    out.append('''    };
}
''')
    return ''.join(out)


def main():
    parser = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    parser.add_argument('--cache', type=pathlib.Path, default=pathlib.Path(tempfile.gettempdir()) / 'jint-cldr-metazones')
    parser.add_argument('--check', action='store_true')
    arguments = parser.parse_args()
    arguments.cache.mkdir(parents=True, exist_ok=True)
    text = generate(arguments.cache)
    if arguments.check:
        committed = OUTPUT.read_text(encoding='utf-8') if OUTPUT.exists() else ''
        if committed != text:
            sys.exit(f'{OUTPUT} is not what CLDR {VERSION} generates; run tools/cldr-metazones/generate.py')
        print(f'{OUTPUT} is what CLDR {VERSION} generates')
        return
    OUTPUT.write_text(text, encoding='utf-8', newline='\n')
    print(f'wrote {OUTPUT}')


if __name__ == '__main__':
    main()
