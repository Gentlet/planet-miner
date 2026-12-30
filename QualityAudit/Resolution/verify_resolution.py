"""Verify the S11 evidence without writing project data or rerunning Unity."""
from collections import Counter
from datetime import datetime, timezone
from hashlib import sha256
from pathlib import Path
import os
import gzip
import json
import re
import sys
from xml.etree import ElementTree as ET

import snapshot as s
from run import repeat_history
import verify as prior
from snapshot import here, root, evidence, digest, require
from verify import read, cases, verified_list

revision = "rev15"
frozen = "d87f487f19e73d60cf508f30c125b71a9b46c42067c134311e037bff67779d21"
index = evidence / "resolution.sha256"
expected_red = {
    'DroneStationDemolitionTests.SessionACRetarget("unpowered")',
    'SessionACBinding.DragOutOfPanel', 'SessionACBinding.PressOnPanel',
    'SessionACCompletion.UnownedFluidAtCompletion',
    'SessionACLiveRelay.RelayDemolition', 'SessionACLiveRelay.RelayDemolitionWithSave',
}


def scope():
    s.no_editor()
    original, current = s.sources()
    require(s.git("rev-parse", "main") == s.HEAD, "local main differs from audit base")
    selected = evidence/revision
    require(digest(selected/'input.txt') == frozen and s.inventory(current) == read(selected/'input.txt'), "Scope mismatch")
    changed = {p: h for p, h in current.items() if original[p] != h}
    require(len(current) == 599 and len(changed) == 37 and s.inventory(changed) == read(selected/'delta.txt'), "Delta mismatch")
    require(digest(selected/'changes.patch') == 'ab58c5f8e9db6c1609fa745f2b87ada86d8578b678472f21dd4407311f20f16b',
            "Diff changed")
    old = evidence / 'rev07/input.txt'
    require(digest(old) == '02108f088e142477a5b7dd5c37b4248e2c4b8e559fbbc75dacf660f11ae19062', old)
    earlier = s.rows(read(old))
    helper_path = evidence/'rev08/input.txt'
    require(digest(helper_path) == '3e09178f37bb2c17a11f1c2dda55f1e3a77f5939cd51a0967bcc9eade64a042c', helper_path)
    helper = s.rows(read(helper_path))
    require(current.keys() == earlier.keys() == helper.keys() and {p for p in helper if helper[p] != earlier[p]} == {
        'Assets/Editor/Tests/TestSupport/BakedV2WorldTestUtility.cs',
        'Assets/Editor/Tests/UndergroundTransportTests.cs'}, 'Unexpected change since rev07')
    comments_path = evidence/'rev09/input.txt'
    require(digest(comments_path) == 'c165cb040e9fddfe76514ef39ae8181202c86973cb0f7f833687d1220573ff95', comments_path)
    comments = s.rows(read(comments_path))
    require(comments.keys() == current.keys() and {p for p in comments if comments[p] != helper[p]} == {
        'Assets/Scripts/Common/DroneTaskNetworkUtility.cs',
        'Assets/Scripts/Systems/Drones/Decision/DroneStationRelocationDecisionSystem.cs',
        'Assets/Scripts/Systems/Drones/Reservation/DroneStationRelocationReservationSystem.cs'}, 'Unexpected change since rev08')
    prep_path = evidence/'rev10/input.txt'
    require(digest(prep_path) == 'be6f5c3f0247d1c2799aba81bfc929bc64daca3b0395eb91b685e14dc554f5e2', prep_path)
    prep = s.rows(read(prep_path))
    def stage(label, expected):
        path = evidence/label/'input.txt'
        require(digest(path) == expected, path)
        return s.rows(read(path))
    occupants = stage('rev11', '96f1498cf12dc57d4906391341fc32e7749cf35412d76f928d53fe6956701d38')
    pending = stage('rev12', '44738b076f21a05797c9e46570a8d1480e9dd7221321d2b46822750cf4409927')
    charge = stage('rev13', '0405207909eb8964bf494fbfaaa386267e41ed1b473bc123ca1bf98f7d0ee1e3')
    precision = stage('rev14', 'dd6a332f7ff76bf5d8436dbbcd0348b753a31e83cb8caee9cf0acfb49108f641')
    for old_input, new_input in ((comments, prep), (prep, occupants)):
        require(old_input.keys() == new_input.keys() and {p for p in new_input if new_input[p] != old_input[p]} == {
            'Assets/Scripts/Saving/GameDroneSaveValidation.cs',
            'Assets/Editor/Tests/ContentSaveCompatibilityTests.cs'}, 'Unexpected change since rev09')
    lifecycle = 'Assets/Scripts/Systems/Drones/Decision/DroneStationLifecycleDecisionSystem.cs'
    tests = 'Assets/Editor/Tests/DroneStationRelocationReplanTests.cs'
    validation = 'Assets/Scripts/Saving/GameDroneSaveValidation.cs'
    for previous, latest, delta in [(occupants, pending, {lifecycle, tests}),
                                    (pending, charge, {lifecycle, tests, validation}),
                                    (charge, precision, {validation}),
                                    (precision, current, {lifecycle, validation,
                                      'Assets/Scripts/Common/DroneStationEligibility.cs',
                                      'Assets/Editor/Tests/DroneStationLifecycleTests.cs',
                                      'Assets/Editor/Tests/ContentSaveCompatibilityTests.cs'})]:
        require(previous.keys() == latest.keys() and {p for p in previous if previous[p] != latest[p]} == delta, delta)
    paths = s.git("diff", "--name-only", "HEAD").splitlines()
    require(len(paths) == 57, 'Unexpected HEAD diff')
    require(not s.git("diff", "--check", "HEAD"), "Whitespace errors")
    for script in [*(here/'Probes').glob("S11*.cs"), *(here/'Diagnostics').glob("*.cs")]:
        target = s.tests/script.name
        require(not target.exists() and not target.with_suffix(".cs.meta").exists(), f"Temporary test remains: {target}")
    print("scope", len(current), "delta", len(changed), "HEAD diff", len(paths), "revision", revision, frozen)
    for folder, manifest, count, fingerprint in [
        (prior.audit, "evidence-index.sha256", 117, "973c6b2e68296ad86f1631a3ef80dacd2eee0905c458ea2d19fcdfa46082f8d0"),
        (prior.evidence, "recheck.sha256", 383, "84a06fc816b51d12dfe5497135f5c37db511b9702aae28d8b524e99e8d650297"),
    ]:
        require(digest(folder/manifest) == fingerprint and len(verified_list(folder/manifest)) == count, folder)
        print("verified previous", folder.name, count)
    # The first repair manifest also recorded its 47 working files. Rebuild those CRLF bytes in memory.
    saved = prior.repairs/'evidence-index.sha256'
    require(digest(saved) == '1afba7610b965af2dcc9672bf4a6d39c1611af387e69b2d1855a7841304c8a53', saved)
    rows = s.rows(read(saved))
    restored = 0
    for name, expected in rows.items():
        path = root/name
        require(path.resolve() == path and root in path.parents, name)
        if name.startswith('Assets/'):
            data = s.materialize(name, original[name]).replace(b'\n', b'\r\n')
            require(sha256(data).hexdigest() == expected, name)
            restored += 1
        else:
            require(digest(path) == expected, name)
    require(len(rows) == 305 and restored == 47, saved)
    print('verified previous SessionARepairs', len(rows)-restored, 'files and', restored, 'pre-change source blobs')
    return {p: current[p] for p in paths}


def command(folder, scene=False, *, expected_input=frozen):
    args = read(folder/'options.txt').splitlines()
    def value(flag):
        return args[args.index(flag)+1]
    require(Path(value('-projectPath' if scene else 'test')) == root and
            Path(value('-logFile')) == folder/'editor.log', folder)
    before = folder/('before.txt' if folder.name.startswith('full') else 'input.txt')
    require(digest(folder/'after.txt') == digest(before) == expected_input, folder)
    if (folder/'before.sha256').is_file():
        require(read(folder/'before.sha256') == read(folder/'after.sha256') and
                verified_list(folder/'after.sha256') == prior.scene_inputs, folder)
    log = read(folder/'editor.log')
    require(all(needle not in log for needle in ('error CS', 'Allocations on the JobTempAlloc',
                                                  'JobTempAlloc has allocations', 'Native Collection has not been disposed')), folder)
    persistent = re.findall(r'Leak Detected : Persistent allocates (\d+) individual', log)
    stacks = list(map(int, re.findall(r'Found (\d+) leak\(s\) from callstack', log)))
    previews = re.findall(r'Leak detected: (\d+) preview scene', log)
    require(previews == ([] if folder.name == 'selection01' else ['2']), folder)
    if folder.name in ('focus11', 'full08', 'full09'):
        assemblies = set(re.findall(r'\] Csc Library/Bee/.*?/(Assembly-CSharp(?:-Editor)?\.dll)\b', log))
        expected = {'focus11': {'Assembly-CSharp.dll', 'Assembly-CSharp-Editor.dll'},
                    'full08': {'Assembly-CSharp-Editor.dll'}, 'full09': set()}
        require(assemblies == expected[folder.name] and '*** Tundra build success' in log, folder)
        require(len(stacks) == 10 and sum(stacks) == 24, folder)
    else:
        require(not stacks, folder)
    if persistent or stacks or previews:
        print('Editor diagnostics', folder.name, 'preview', previews, 'Persistent', persistent,
              'stack groups', len(stacks), 'reported allocations', sum(stacks))
    require(log.count('Leak Detected : Persistent') == len(persistent), folder)
    if persistent:
        old_log = read(prior.audit/'clipbefore03/clipbefore03.log')
        require(scene and persistent == ['8'] and 'Leak Detected : Persistent allocates 8 individual' in old_log and
                0 < log.find('Cleanup mono') < log.find('Leak Detected : Persistent'), 'Unmatched warning ' + folder.name)
    if scene:
        editor = os.environ.get('UNITY_EDITOR_PATH')
        require(editor, 'Set UNITY_EDITOR_PATH to the Editor executable recorded in the scene evidence')
        require(Path(args[0]) == Path(editor).expanduser().resolve() and '-batchmode' in args and
                value('-executeMethod') == 'SessionAPlay.Run' and value('-sessionAAudit') == folder.name, folder)
        return
    require(value('--mode') == 'EditMode' and value('--editor-version') == '6000.6.8f1' and
            Path(value('--output')) == folder/'results.xml', folder)
    tests = cases(folder/'results.xml')
    failed = sum(n for (_, status), n in tests.items() if status == "Failed")
    require(int(read(folder/'exit.txt')) == (8 if failed else 0), folder)
    cli = read(folder/'cli.txt')
    start = re.search(r'(?m)^\{\s*"success"', cli)
    require(start, folder)
    summary, _ = json.JSONDecoder().raw_decode(cli[start.start():])
    require(summary['command'] == 'test' and summary['success'] == (failed == 0), folder)
    if failed:
        require(any(error["code"] == "TESTS_FAILED" for error in summary["errors"]), folder)
    else:
        data = summary["data"]
        require(Path(data["projectPath"]) == root and Path(data["reports"]["nunit"]) == folder/'results.xml', folder)
    if '--filter' in args:
        filters = value('--filter').split(';')
        require(all(any(q in name for q in filters) for name, status in tests), "unexpected test " + folder.name)
        require(verified_list(folder/'before.sha256') == prior.scene_inputs, folder)
        if not folder.name.startswith('focus'):
            require({p.name[:-7] for p in folder.glob('*.cs.txt')} == set(filters), folder)
            for name in filters:
                source = (prior.here if name.startswith("SessionAC") else here)/'Probes'/(name+'.cs')
                if name in ('SlotPublicationExperiment', 'RejectedOverwriteMenu', 'SelectionButtonTrace'):
                    source = here/'Diagnostics'/(name+'.cs')
                raw = source.read_bytes()
                if folder.name.startswith('history'):
                    require(name == 'S11RejectionHistory', name)
                    raw = repeat_history(raw)
                require(raw == (folder/(source.name+'.txt')).read_bytes(), name)
    else:
        require(folder.name.startswith("full"), folder)
    print(folder.name, "passed", sum(tests.values())-failed, "failed", failed)
    return tests


def check_workload_times(folder, modified):
    run = ET.parse(folder/'results.xml').getroot()
    def inside(node, stamp):
        def epoch(field):
            return datetime.strptime(node.get(field), "%Y-%m-%d %H:%M:%SZ").replace(tzinfo=timezone.utc).timestamp()
        return epoch('start-time') <= stamp < epoch('end-time') + 1
    expected = {f'load-{n}.json' for n in (10, 50, 100, "progress")}
    require(set(modified) == expected and all(inside(run, stamp) for stamp in modified.values()),
            f"Missing or stale workload files: {folder.name}")
    for n in (10, 50, 100):
        name = f'DroneFullPipelineTests.Load_RepeatedAutomaticTransport_SettlesWithoutLosingItemsOrClaims({n})'
        test, = (node for node in run.iter('test-case') if node.get('fullname') == name)
        require(inside(test, modified[f'load-{n}.json']), name)
        if n == 100:
            require(inside(test, modified['load-progress.json']), name)


def captured_times(folder, reference):
    archived = folder/'Task920'
    items = json.loads(read(archived/'captured-utc.txt'))
    times = {}
    require(len(items) == 4, folder)
    for item in items:
        name = item['Name']
        live = 'Logs/Task920/' + name
        require(live in reference and name == Path(name).name and name not in times, name)
        require(item['ArchiveSha'].lower() == digest(archived/name), name)
        require(item['RestoredSha'].lower() == reference[live], name)
        stamp = item['SourceUtc']
        require(stamp.endswith('Z') and stamp == item['ArchiveUtc'], name)
        times[name] = datetime.fromisoformat(stamp.replace('Z', '+00:00')).timestamp()
    require(set(times) == {p.name for p in archived.glob('*.json')}, archived)
    return times


def workload(folder):
    archived = folder/'Task920'
    reference = s.rows(read(prior.audit/'evidence-index.sha256'))
    times = captured_times(folder, reference)
    check_workload_times(folder, times)
    for filename in times:
        name = 'Logs/Task920/' + filename
        require(digest(evidence/'legacy-Task920'/filename) == reference[name] == digest(root/name), name)
    progress = json.loads(read(archived/'load-progress.json'))
    require(progress == {'drones':100, 'tick':1800, 'waves':4, 'peakActive':100}, folder)
    for n,coal in ((10,1), (50,15), (100,30)):
        record = json.loads(read(archived/f'load-{n}.json'))
        keys = ('Drones','PeakActiveDrones','InitialItems','Ticks','Systems','CompletedWaves','CoalConsumed','UnityVersion')
        require([record[k] for k in keys] == [n,n,n*20,2000,113,4,coal,'6000.6.8f1'], folder)


def full(label, files):
    folder = evidence/label
    require(s.rows(read(folder/'input.txt')) == files, "tracked files differ")
    tests = command(folder)
    require("--filter" not in read(folder/'options.txt') and all(status == "Passed" for _,status in tests), label)
    workload(folder)
    return tests

def scene(label):
    folder = evidence/label
    command(folder, scene=True)
    require(verified_list(folder/'after.sha256') == prior.scene_inputs, folder)
    for original in (here.parent/'Probes/SessionAPlay.cs', prior.here/'Probes/SessionACScene.cs'):
        actual = folder/(original.name+'.txt')
        current = original.read_bytes().replace(b'"TestResults", "SessionA",', b'"TestResults", "SessionAResolution",')
        require(actual.read_bytes() == current, actual)
    menu = read(folder/'play.txt')
    require('Assets/Scenes/V2 Test Scene.unity / disabled before Play' in menu and 'ticks 60 / Paused' in menu and
            'Paused save verified / schema 15' in menu and 'Title / continue requested' in menu and
            prior.slot(folder/'Saves/slot-01.sav') == 15, folder)
    require(read(folder/'success') == "PASS" and menu.rstrip().endswith("PASS") and
            'ticks 120 / Restored ticks verified' in menu and int(read(folder/'exit.txt')) == 0, folder)
    trace = read(folder/'clipboard.txt').strip()
    require(prior.clipboard(trace, label) == 'PASS', folder)
    require('BuildingSettings=13000001' in trace, label)
    if label.startswith('clipbefore'):
        require('Construction=13000001, BuildingSettings=13000001' in trace, label)
    values = list(map(float, re.findall(r'active=True, progress=([0-9.eE+-]+)', trace)))
    next_value = re.search(r'Next TickCompleted.*progress=([0-9.eE+-]+)', trace)
    require(len(values) == 1 and next_value and float(next_value[1]) > values[0], folder)
    print(label, "paid progress", values[0], "->", float(next_value[1]), "restore 120 PASS")


def probes(main, fixtures, edge):
    baseline = Counter()
    for label in prior.probes:
        baseline.update(cases(prior.evidence/label/'results.xml'))
    combined = command(evidence/main) + command(evidence/fixtures)
    require(len(baseline) == len(combined) == sum(baseline.values()) == sum(combined.values()) == 74, 'Probe totals')
    earlier = {name for name, status in baseline if status == "Failed"}
    failed = {name for name, status in combined if status == "Failed"}
    require(len(earlier) == 30 and failed == expected_red and failed <= earlier and
            {name for name, _ in combined} == {name for name, _ in baseline}, 'Changed probe outcomes')
    for label in (main, fixtures):
        for t in ET.parse(evidence/label/'results.xml').iter('test-case'):
            if t.get('result') != 'Failed':
                continue
            name, why = t.get('fullname'), t.findtext('failure/message', '')
            if 'UnownedFluid' in name:
                require('InvalidDataException' in why and '완공 레시피 요청' in why, name)
            if 'RelayDemolition' in name:
                require('After 2400 ticks: original claims=0, source stock=0, live=1, main=51' in why, name)
            if 'Retarget' in name:
                require('near=0, far=0, cargo=1, dock changes=1' in why, name)
            if 'Binding' in name:
                require('moved=2' in why, name)
    print('unaltered probes', '44/74 -> 68/74, 24 fixed, 0 newly failing, 6 raw failures')
    extra = command(evidence/edge)
    expected = cases(evidence/'edge12/results.xml') | cases(evidence/'scale01/results.xml')
    require(expected == cases(evidence/'edge14/results.xml') and sum(expected.values()) == 42, edge)
    for label, source, reds, version in [('preparation01', 'S11Preparation', 7, 'rev09'),
                                         ('owner02', 'S11PreparationOwner', 8, 'rev09'),
                                         ('origin04', 'S11StationOrigin', 2, 'rev10')]:
        folder = evidence/label
        prior_tests = cases(folder/'results.xml')
        require(digest(folder/'input.txt') == digest(evidence/version/'input.txt') == digest(folder/'after.txt'), label)
        require((folder/(source+'.cs.txt')).read_bytes() == (here/'Probes'/(source+'.cs')).read_bytes(), label)
        require(sum(n for (_, result), n in prior_tests.items() if result == 'Failed') == reds, label)
        for (name, _), count in prior_tests.items():
            expected[name, 'Passed'] += count
    first_failure = read(evidence/'preparation01/results.xml')
    require("Index 0 is out of range in DynamicBuffer" in first_failure and
            all(code in first_failure for code in ('DroneStationRelocationApplySystem.OnUpdate', 'completed=3/2', 'completed=2/3')), 'Missing first reproduction')
    require(expected == cases(evidence/'edge16/results.xml') and sum(expected.values()) == 76, 'rev11 regression suite')
    pending = evidence/'pending05'
    require(digest(pending/'input.txt') == digest(evidence/'rev12/input.txt') == digest(pending/'after.txt'), pending)
    require(digest(pending/'results.xml') == '29fc9d1251e352e6306c66164f276af8ec2a370ff9626f05919e79fc93044c06', pending)
    require((pending/'S11Pending.cs.txt').read_bytes() == (here/'Probes/S11Pending.cs').read_bytes(), pending)
    for (name, status), count in cases(pending/'results.xml').items():
        expected[name, 'Passed'] += count
    pending_red = {t.get('fullname') for t in ET.parse(pending/'results.xml').iter('test-case') if t.get('result') == 'Failed'}
    require(pending_red == {'S11Pending.ChargingBeforeDeparture("idle")', 'S11Pending.ChargingBeforeDeparture("request")',
                           'S11Pending.ChargingBeforeDeparture("dockReceipt")', 'S11Pending.RelayRecharge("pending")'}, pending)
    before = cases(evidence/'pending01/results.xml')
    require(sum(n for (name,status),n in before.items() if status == 'Failed') == 6 and sum(before.values()) == 9, before)
    require(digest(evidence/'pending01/S11Pending.cs.txt') == digest(evidence/'pending02/S11Pending.cs.txt'), pending)
    for (name,status),count in before.items():
        require(extra[name,'Passed'] == count, name)
    require(expected == cases(evidence/'edge17/results.xml') and sum(expected.values()) == 90, 'rev13 regression suite')
    precision = evidence/'precision01'
    require(digest(precision/'input.txt') == digest(evidence/'rev13/input.txt') == digest(precision/'after.txt'), precision)
    require(digest(precision/'results.xml') == 'f09f58a0e8bcb6c49f40ac89aff77fe7cff960488571c3fdac6ed6d7c72f3509', precision)
    require((precision/'S11Precision.cs.txt').read_bytes() == (here/'Probes/S11Precision.cs').read_bytes(), precision)
    require(read(precision/'results.xml').count('Invalid after tick ') == 4, precision)
    for (name, status), count in cases(precision/'results.xml').items():
        expected[name, 'Passed'] += count
    require(expected == cases(evidence/'edge18/results.xml') and sum(expected.values()) == 92, 'rev14 regression suite')
    owners = Counter()
    for label, source, reds, fingerprint in (
        ('class01', 'S11Classification', 6, '6e1a24e8b02cf43c961d6eb37c6a9ea4396c2ea0aa1488767132d10bafeb6e25'),
        ('markers01', 'S11OrphanMarkers', 6, 'db9592a4909837840a8df24e1310dfb3dd97350c47979a025bda26cd06071cd3'),
        ('cargo01', 'S11RelocationCargo', 4, 'f015da666f86c16ac41a16c12c5a1b39d16353f21e23cde9c371aa4ac3fd6ae1')):
        folder = evidence/label
        require(digest(folder/'input.txt') == digest(evidence/'rev14/input.txt') == digest(folder/'after.txt'), label)
        require(digest(folder/'results.xml') == fingerprint and int(read(folder/'exit.txt')) == 8, label)
        require((folder/(source+'.cs.txt')).read_bytes() == (here/'Probes'/(source+'.cs')).read_bytes(), label)
        control = cases(folder/'results.xml')
        require(sum(n for (_, result), n in control.items() if result == 'Failed') == reds, label)
        for (name, state), count in control.items():
            owners[name, 'Passed'] += count
    require(owners == command(evidence/'owners15') and sum(owners.values()) == 24, 'Ownership regressions')
    ended = command(evidence/'ended02')
    assignment = command(evidence/'assignment01')
    require(sum(ended.values()) == 6 and sum(assignment.values()) == 2, 'Owner controls')
    expected.update(owners + ended + assignment)
    require(extra == expected and sum(extra.values()) == 124 and all(status == 'Passed' for _,status in extra), edge)
    require({p.name for p in (here/'Probes').glob('S11*.cs')} == {p.name[:-4] for p in (evidence/edge).glob('S11*.cs.txt')}, edge)
    reports = {t.get('fullname'):t.findtext('output','') for t in ET.parse(evidence/edge/'results.xml').iter('test-case')}
    before = read(evidence/'class01/results.xml')
    require(before.count('claims=0, total=51/52') == 2 and before.count('recapture:') == 4, 'Missing stock loss or failed recapture')
    require(read(evidence/'markers01/results.xml').count('tick=120, preparing=') == 6, 'Unowned markers')
    stuck = read(evidence/'cargo01/results.xml')
    for refusals in (111, 115):
        require(stuck.count(f'ticks=240, Store/Busy={refusals}, claims=1') == 2, 'Cargo reproduction')
    for i in (0, 1, 2):
        name = f'S11Classification.StoreWithAnotherTasksReservation({i})'
        output = reports[name]
        require(output.count('Store: Rejected') == i and 'claims=1, total=52/52' in output, name)
        require(f'capture rejected={i > 0}, restore rejected={i > 0}' in output, name)
    for state in ('both', 'retired', 'disabled', 'cancel', 'retry', 'roster-cancel'):
        name = f'S11EndedOwner.Release("{state}")'
        require(f'tick=1, preparing={state == "retry"}, pending=False' in reports[name], name)
    require('two relocations, one separate active worker, recaptured' in reports['S11Assignment.ClaimingAnOccupiedWorker(False)'] and
            'reciprocal links, relocation worker claimed, capture and restore rejected' in reports['S11Assignment.ClaimingAnOccupiedWorker(True)'],
            'Assignment owner control')
    for state in ('idle', 'request', 'dockReceipt'):
        name = f'S11Pending.ChargingBeforeDeparture("{state}")'
        require('refused capture=True, refused restore=True' in reports[name], name)
    for state in ('original', 'pending'):
        name = f'S11Pending.RelayRecharge("{state}")'
        require('tick=1, docked=True, charge before=5' in reports[name] and
                'tick=96, docked=False, charge before=100' in reports[name], name)
    for kind in ('stock', 'docked', 'both'):
        for action in ('clear', 'cancel', 'cut'):
            name = f'S11Pending.PendingLaunch("{kind}","{action}")'
            trace = reports[name]
            require('tick=1, stock=1, docked=True' in trace and '/Busy, automatic=False, relocation=True' in trace, name)
            if action == 'clear':
                require('tick=3, stock=0, docked=False' in trace, name)
            elif action == 'cancel':
                require('Activate/Applied, automatic=True, relocation=False, actor linked=False' in trace and
                        re.search('tick=2, stock=1, docked=(True|False), owner claims=0', trace), name)
            else:
                require(trace.count('stock=1, docked=True, owner claims=2') == 5, name)
    require(reports['DroneStationDemolitionTests.S11Precision(8388610)'].count('result=Dock/Busy') == 4 and
            'result=Store/Applied' in reports['DroneStationDemolitionTests.S11Precision(10)'], 'Precision control')
    for name in ('S11RelayTrace.RelayDemolition', 'S11RelayTrace.RelayDemolitionWithSave'):
        log = reports[name]
        require('Post-cut: source stock=1, docked=True' in log and 'relocation=False' in log and
                'Demand=BuildingDemolition' in log and 'tick=2400, claims=0, active=1, main=51, source=0' in log, name)
    require('PMSV 18' in reports['S11RelayTrace.RelayDemolitionWithSave'], edge)
    require('Old task=True, current roster=0' in reports['DroneStationDemolitionTests.S11StationOriginCharger(True)'], edge)
    for name in ('docked', 'enrolled'):
        output = reports[f'S11StationOrigin.SourceOccupants("{name}")']
        require('Refund delivered' in output and 'iron=5, claims=0' in output, name)
    require('After a miss. request=-1, active=True, recipe=13000001' in reports['S11PaidCopy.CopyMissDoesNotReplayOldClearOntoAPaidCycle'], edge)
    for name in ('S11SlotAccess.OverwriteWithAReaderHoldingTheTarget', 'S11SlotAccess.OverwriteWithConcurrentWriter'):
        require('Primary intact during lock' in reports[name], name)
    return combined, extra


def io_evidence(extra):
    identity = 'S11RejectionHistory.TwoRejectedFiles_KeepIndependentWarningsWhenTheFirstReturns'
    for label, fingerprint in (
        ('edge19', 'f43c6893c482a4191a1edf317691bfd23050139acac4e9155b657ca5948854d4'),
        ('edge20', '8e3768669dc2d753ffbe44cbfcb9d321135ed21b1e9db39c701540222b13439a')):
        folder = evidence/label
        intermittent = command(folder)
        require(intermittent-extra == Counter({(identity, 'Failed'): 1}) and
                extra-intermittent == Counter({(identity, 'Passed'): 1}), 'Original IO failure not accounted for')
        require(digest(folder/'results.xml') == fingerprint and
                'S11RejectionHistory.cs:51' in read(folder/'results.xml'), folder)
    folder = evidence/'io01'
    io = command(folder)
    require(digest(folder/'results.xml') == 'a5cffdc5efcecddf116d0554f1d73952e9812e82c3576a351fefa73241fd8212', folder)
    for case in ET.parse(folder/'results.xml').iter('test-case'):
        name, log = case.get('fullname'), case.findtext('output', '')
        if 'observation=False' in log:
            require(io[name,'Passed'] == 1 and 'attempts=256, failures=0, held and released=16' in log, name)
        else:
            require(io[name,'Failed'] == 1 and 'Reader held: replace/IOException/80070020' in log and
                    'failure=replace/IOException/80070497' in log and 'temp=True primaryUnchanged=True' in log, name)
    for path in ('edge09/history', 'edge19/history', 'edge20/history', 'io01/steps-False/7', 'io01/steps-True/5'):
        primary = evidence/path/'Saves/slot-01.sav'
        staged = primary.with_suffix('.sav.tmp')
        require(prior.slot(primary) == prior.slot(staged) == 15, path)
        left, right = (gzip.decompress(f.read_bytes()[46:]) for f in (primary, staged))
        require(left[:6] == right[:6] and left[6:14] != right[6:14] and left[14:] == right[14:], path)
    print('Five IO pairs retained. All five bodies match except for the save timestamp.')

    # The first menu driver targeted a disabled HUD button during pause.
    initial = evidence/'menu01/results.xml'
    require(digest(initial) == '041f3e16dff84a2784e88e5c7ae9218d6981c514b4a265242ee235340444c386', initial)
    folder = evidence/'menu02'
    menu = command(folder)
    actions = ('cancel', 'writer', 'reader', 'different')
    expected = [f'RejectedOverwriteMenu.ChangedFileAndWriteFailure("{action}")' for action in actions]
    require(cases(initial) == Counter((name, 'Failed') for name in expected) and
            menu == Counter((name, 'Passed') for name in expected), folder)
    details = {case.get('fullname'): case.findtext('output', '') for case in ET.parse(folder/'results.xml').iter('test-case')}
    for action, name in zip(actions, expected):
        require(f'A/B/A, {action}, rejected prompts, paused session and original bytes preserved, no publish' in details[name], name)
        primary = folder/action/'session/Saves/slot-01.sav'
        other = folder/action/'independent/Saves/slot-01.sav'
        require(prior.slot(primary) == prior.slot(other) == 15 and
                (digest(primary) == digest(other)) == (action == 'different'), name)


def history_series():
    name = 'S11RejectionHistory.TwoRejectedFiles_KeepIndependentWarningsWhenTheFirstReturns'
    expected = Counter((f'{name}({i})', 'Passed') for i in range(1, 33))
    for run, source in enumerate(('rev09', 'rev10', 'rev11', 'rev14', 'rev15'), 1):
        folder = evidence/f'history{run:02d}'
        recorded = command(folder, expected_input=digest(evidence/source/'input.txt'))
        require(recorded == expected, folder)
        for i in range(1, 33):
            require(prior.slot(folder/f'history{i}/Saves/slot-01.sav') == 15, i)


def compare_shutdown_stacks():
    # Compare only the three full suites. Managed wrapper addresses and two source lines moved.
    original = s.rows(read(s.scope))
    moved = {}
    for path, old, new in (('Assets/Scripts/Input/GameSessionStartView.cs', 290, 291),
                           ('Assets/Editor/Tests/ModSelectionTests.cs', 529, 583)):
        row = s.materialize(path, original[path]).decode('utf-8-sig').splitlines()[old-1]
        require(row == read(root/path).splitlines()[new-1], path)
        moved[f'/{path}:{new})'] = f'/{path}:{old})'

    def stacks(folder):
        counts = Counter()
        log = read(folder/'editor.log')
        for n, frames in re.findall(r'(?m)^Found (\d+) leak\(s\) from callstack:\n((?:0x[^\n]*\n)+)', log):
            frames = re.sub(r'(?m)^0x[0-9a-fA-F]+ ', '0x ', frames)
            frames = re.sub(r'(wrapper_native_(?:indirect_)?)[0-9a-fA-F]{16}\b', r'\1PTR', frames)
            if folder.name != 'full04':
                for new, old in moved.items():
                    frames = frames.replace(new, old)
            counts[int(n), frames] += 1
        require(len(counts) == sum(counts.values()) == 10 and
                sum(n for n, _ in counts) == 24 and sum(f.count('\n') for _, f in counts) == 169, folder)
        return counts

    previous = stacks(prior.evidence/'full04')
    require(stacks(evidence/'full08') == previous == stacks(evidence/'full09'), 'Different shutdown stacks')
    print('Matched 10 shutdown groups and 169 frames across full04 (recheck), full08 and full09.')


def verify_selection():
    folder = evidence/'selection01'
    results = command(folder)
    expected = {'SelectionButtonTrace.LastIndependentPressMatchesForwardIntervals':
                'Selection intervals: traces=257424, selected=39561, mismatches=0'}
    for ui in (True, False):
        expected[f'SelectionButtonTrace.UiAfterWorldRelease({ui})'] = (
            f'UI press={ui}, delivered={not ui}, selectedNext={not ui}')
    require(results == Counter((key, 'Passed') for key in expected), folder)
    for case in ET.parse(folder/'results.xml').iter('test-case'):
        require(expected[case.get('fullname')] in case.findtext('output', ''), case.get('fullname'))


def documentation():
    count = 0
    for doc in (here/'README.md', here/'Verification.md'):
        body = read(doc)
        require(frozen in body and revision in body and '\u00b7' not in body, doc)
        for link in re.findall(r'\]\(([^)]+)\)', body):
            name, _, anchor = link.partition('#')
            target = (doc.parent/name).resolve() if name else doc
            require(root in target.parents and target.is_file(), link)
            if re.fullmatch(r'L\d+', anchor):
                require(1 <= int(anchor[1:]) <= len(read(target).splitlines()), link)
            elif anchor:
                headings = re.findall(r'^#+ (.+)$', read(target), re.M)
                slugs = {re.sub(r'[^\w -]', '', heading).lower().replace(' ', '-') for heading in headings}
                require(anchor in slugs, link)
            count += 1
    print('checked local report links', count)


def seal(make):
    files = set()
    for folder in (here, evidence):
        for path in folder.rglob('*'):
            if path == index or not path.is_file() or path.suffix in ('.pyc', '.lock'):
                continue
            if 'tmp' in path.relative_to(folder).parts or '__pycache__' in path.parts:
                continue
            require(path.resolve() == path, path)
            files.add(path)
    if make:
        with index.open('x', encoding='utf-8', newline='\n') as file:
            for p in sorted(files):
                file.write(f"{digest(p)}  {p.relative_to(root).as_posix()}\n")
    require(verified_list(index) == files, index)
    print('resolution SHA-256 files', len(files))


def main():
    mode = sys.argv[1:]
    require(mode in ([], ['--preflight'], ['--seal']), 'Usage: verify_resolution.py [--preflight | --seal]')
    current = scope()
    original = cases(prior.evidence/'full04/results.xml')
    check = cases(evidence/'full05/results.xml')
    require(not (original-check) and sum(check.values()) == 1701, 'rev11 full suite')
    for earlier in ('full05', 'full06'):
        folder = evidence/earlier
        require(digest(folder/'before.txt') == digest(folder/'after.txt') == digest(evidence/'rev11/input.txt'), folder)
        require(cases(folder/'results.xml') == check, folder)
        workload(folder)
    middle = evidence/'full07'
    require(digest(middle/'before.txt') == digest(middle/'after.txt') == digest(evidence/'rev14/input.txt'), middle)
    workload(middle)
    previous = cases(middle/'results.xml')
    require(sum(previous.values()) == 1704 and not (check-previous), middle)
    run = full("full08", current)
    require(run == full("full09", current) and not (original-run) and not (previous-run) and
            sum(original.values()) == 1669 and sum(run.values()) == 1711, "Regression or incomplete suite")
    print("existing results preserved", sum(original.values()), "additional", sum((run-original).values()))
    compare_shutdown_stacks()
    focus = evidence/'focus11'
    subset = command(focus)
    args = read(focus/'options.txt').splitlines()
    filters = args[args.index('--filter')+1].split(';')
    matched = {f for f in filters if any(f in name for name, _ in run)}
    require(len(filters) == 14 and len(matched) == 14, focus)
    selected = Counter({key: n for key, n in run.items() if any(f in key[0] for f in filters)})
    require(subset == selected and sum(subset.values()) == 407 and not ((run-original)-subset),
            'Targeted run differs from full or omitted new cases')
    raw, extra = probes("probes07", "fixtures06", "edge21")
    io_evidence(extra)
    verify_selection()
    scale = command(evidence/'scale06')
    require(not (scale - extra) and sum(scale.values()) == 5, "Scale result discrepancy")
    history_series()
    for label in ("clipbefore08", "clipafter04", "clipbefore09"):
        scene(label)
    saves = [p for p in evidence.rglob('*.sav') if 'tmp' not in p.relative_to(evidence).parts]
    versions = Counter(prior.slot(f) for f in saves)
    require(versions == {15: 469, 18: 814}, 'Unexpected test save inventory')
    print("PMGZ integrity, PMSV versions", dict(versions))
    temporary = {p: prior.slot(p) for p in evidence.rglob('*.sav.tmp') if 'tmp' not in p.relative_to(evidence).parts}
    require(temporary == {evidence/name/'Saves/slot-01.sav.tmp': 15 for name in
                          ('edge09/history', 'edge19/history', 'edge20/history', 'io01/steps-False/7',
                           'io01/steps-True/5', 'menu02/reader/session')},
            'Unexpected temporary saves')
    for tmp, version in temporary.items():
        print('unpublished save', tmp.relative_to(evidence), version)
    documentation()
    if mode != ['--preflight']:
        seal(mode == ['--seal'])
    print('Evidence consistent. Six original probe failures and Editor diagnostics are retained. This is not a clean test verdict.')


if __name__ == '__main__':
    try:
        main()
    except (Exception, SystemExit) as exc:
        print('Evidence mismatch:', exc, file=sys.stderr)
        sys.exit(2)

