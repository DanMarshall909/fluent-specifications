import assert from 'node:assert/strict';
import { spawn } from 'node:child_process';
import { chmodSync, existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';

const root = process.cwd();
const publisher = join(root, 'eng', 'Publish-PackageSuite.sh');
const version = '3.1.0';
const previousVersion = '3.0.1';
const frameworks = ['net10.0', 'net11.0'];
const starterBefore = ['1.0.0', '1.1.0', '2.0.0', '3.0.0', previousVersion];
const extensionsBefore = ['2.0.0', '3.0.0', previousVersion];
const starter = 'DanMarshall.FluentSpecifications';
const extensions = [
  `${starter}.Repositories`,
  `${starter}.Expressions`,
  `${starter}.EntityFrameworkCore`,
];
const suite = [starter, ...extensions];
const apiKey = 'secret-api-key-value';
const forbidden =
  'error: Response status code does not indicate success: 403 (The specified API key is invalid, has expired, or does not have permission to access the specified package.).';
const duplicate =
  `error: Response status code does not indicate success: 409 (A package with ID '${starter}' and version '${version}' already exists and cannot be modified.).`;

const crcTable = Array.from({ length: 256 }, (_, index) => {
  let value = index;
  for (let bit = 0; bit < 8; bit += 1) value = value & 1 ? 0xedb88320 ^ (value >>> 1) : value >>> 1;
  return value >>> 0;
});

function crc32(buffer) {
  let crc = 0xffffffff;
  for (const byte of buffer) crc = crcTable[(crc ^ byte) & 0xff] ^ (crc >>> 8);
  return (crc ^ 0xffffffff) >>> 0;
}

// A stored (uncompressed) zip archive, which is all a .nupkg needs to be here.
function zip(entries) {
  const locals = [];
  const central = [];
  let offset = 0;
  for (const [name, text] of Object.entries(entries)) {
    const nameBytes = Buffer.from(name);
    const data = Buffer.from(text);
    const local = Buffer.alloc(30);
    local.writeUInt32LE(0x04034b50, 0);
    local.writeUInt16LE(20, 4);
    local.writeUInt32LE(crc32(data), 14);
    local.writeUInt32LE(data.length, 18);
    local.writeUInt32LE(data.length, 22);
    local.writeUInt16LE(nameBytes.length, 26);
    const directory = Buffer.alloc(46);
    directory.writeUInt32LE(0x02014b50, 0);
    directory.writeUInt16LE(20, 4);
    directory.writeUInt16LE(20, 6);
    local.copy(directory, 16, 14, 26);
    directory.writeUInt16LE(nameBytes.length, 28);
    directory.writeUInt32LE(offset, 42);
    locals.push(local, nameBytes, data);
    central.push(directory, nameBytes);
    offset += 30 + nameBytes.length + data.length;
  }
  const directoryBytes = Buffer.concat(central);
  const end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50, 0);
  end.writeUInt16LE(Object.keys(entries).length, 8);
  end.writeUInt16LE(Object.keys(entries).length, 10);
  end.writeUInt32LE(directoryBytes.length, 12);
  end.writeUInt32LE(offset, 16);
  return Buffer.concat([...locals, directoryBytes, end]);
}

const defaultDependencyExclude = 'Build,Analyzers';

function nupkg(id, {
  dependencyVersion = version,
  dependencyExclude = defaultDependencyExclude,
  commit = 'local',
  files = {},
} = {}) {
  const dependencies = frameworks
    .map((framework) => id === starter
      ? `<group targetFramework="${framework}" />`
      : `<group targetFramework="${framework}"><dependency id="${starter}" version="${dependencyVersion}" exclude="${dependencyExclude}" /></group>`)
    .join('');
  return zip({
    [`${id}.nuspec`]: `<?xml version="1.0" encoding="utf-8"?>
<package xmlns="http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd">
  <metadata>
    <id>${id}</id>
    <version>${version}</version>
    <repository type="git" url="https://example.invalid" commit="${commit}" />
    <dependencies>${dependencies}</dependencies>
  </metadata>
</package>`,
    ...Object.fromEntries(frameworks.map((framework) => [`lib/${framework}/Library.dll`, 'binary'])),
    'README.md': 'readme',
    ...files,
  });
}

// Serves a stand-in for the nuget.org flat container, and runs the publisher against it.
// `published` maps a package ID to its listed versions and, for `version`, its .nupkg bytes.
async function publish({ published = {}, pushes = {}, candidate = version } = {}) {
  const directory = mkdtempSync(join(tmpdir(), 'fspec publish '));
  const routes = new Map();
  for (const [id, { versions, archive }] of Object.entries(published)) {
    const lower = id.toLowerCase();
    routes.set(`/${lower}/index.json`, JSON.stringify({ versions }));
    if (archive) routes.set(`/${lower}/${candidate}/${lower}.${candidate}.nupkg`, archive);
  }
  const server = createServer((request, response) => {
    const body = routes.get(request.url);
    response.writeHead(body === undefined ? 404 : 200);
    response.end(body);
  });
  try {
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    for (const id of suite) {
      writeFileSync(join(directory, `${id}.${candidate}.nupkg`), nupkg(id));
      writeFileSync(join(directory, `${id}.${candidate}.snupkg`), 'symbols');
    }
    for (const [id, { exit = 0, output = 'Your package was pushed.' }] of Object.entries(pushes)) {
      writeFileSync(join(directory, `${id}.${candidate}.nupkg.exit`), String(exit));
      writeFileSync(join(directory, `${id}.${candidate}.nupkg.out`), `${output}\n`);
    }
    const stub = join(directory, 'push stub.sh');
    writeFileSync(
      stub,
      [
        '#!/usr/bin/env bash',
        'printf \'%s\\n\' "${1##*/}" >>"${1%/*}/pushes.log"',
        'printf \'%s\\n\' "$*"',
        'if [[ -f "$1.out" ]]; then cat "$1.out"; else echo "Your package was pushed."; fi',
        'if [[ -f "$1.exit" ]]; then exit "$(cat "$1.exit")"; fi',
        '',
      ].join('\n'),
    );
    chmodSync(stub, 0o755);

    const child = spawn(
      'bash',
      [
        publisher,
        '--version', candidate,
        '--packages-path', directory,
        '--source', 'https://example.invalid/index.json',
        '--package-base-uri', `http://127.0.0.1:${server.address().port}`,
      ],
      { cwd: root, env: { ...process.env, NUGET_API_KEY: apiKey, FSPEC_NUGET_PUSH_COMMAND: stub } },
    );
    let output = '';
    child.stdout.on('data', chunk => { output += chunk; });
    child.stderr.on('data', chunk => { output += chunk; });
    const status = await new Promise(resolve => child.on('close', resolve));
    const log = join(directory, 'pushes.log');
    const pushed = existsSync(log)
      ? readFileSync(log, 'utf8').split('\n').filter(Boolean)
        .map(name => name.replace(`.${candidate}.nupkg`, ''))
      : [];
    const summary = Object.fromEntries(
      (output.split('Publication summary')[1] ?? '').split('\n')
        .map(line => line.match(/^\s*(DanMarshall\.\S+)\s+->\s+(.*)$/))
        .filter(Boolean)
        .map(match => [match[1], match[2]]),
    );
    assert.ok(!output.includes(apiKey), `the API key must never be printed:\n${output}`);
    return { status, output, pushed, summary };
  } finally {
    server.close();
    rmSync(directory, { recursive: true, force: true });
  }
}

const releasedStarter = (archive = nupkg(starter, { commit: 'published' })) => ({
  versions: [...starterBefore, version],
  archive,
});

// The suite as it stands before this release: every package has the previous version.
const suiteBefore = () => Object.fromEntries([
  [starter, { versions: starterBefore }],
  ...extensions.map(id => [id, { versions: extensionsBefore }]),
]);

const releasedSuite = () => Object.fromEntries([
  [starter, releasedStarter()],
  ...extensions.map(id => [id, { versions: [...extensionsBefore, version], archive: nupkg(id) }]),
]);

test('publishing a new suite pushes all four packages', async () => {
  const run = await publish({ published: suiteBefore() });

  assert.equal(run.status, 0, run.output);
  assert.deepEqual(run.pushed, suite);
  assert.deepEqual(run.summary, Object.fromEntries(suite.map(id => [id, 'published now'])));
});

test('resuming skips the published starter and pushes the three missing packages', async (context) => {
  const run = await publish({ published: { [starter]: releasedStarter() } });
  context.diagnostic(run.output);

  assert.equal(run.status, 0, run.output);
  assert.deepEqual(run.pushed, extensions);
  assert.equal(run.summary[starter], 'already published');
  for (const id of extensions) assert.equal(run.summary[id], 'published now');
  assert.match(run.output, /published from commit published, local build from commit local/);
});

test('resuming a complete release pushes nothing and succeeds', async () => {
  const run = await publish({ published: releasedSuite() });

  assert.equal(run.status, 0, run.output);
  assert.deepEqual(run.pushed, []);
  assert.deepEqual(run.summary, Object.fromEntries(suite.map(id => [id, 'already published'])));
});

test('a refused package does not stop the others and is reported with a hint', async () => {
  const run = await publish({ pushes: { [extensions[0]]: { exit: 1, output: forbidden } } ,
    published: { [starter]: releasedStarter() } });

  assert.equal(run.status, 1, run.output);
  assert.deepEqual(run.pushed, extensions);
  assert.match(run.summary[extensions[0]], /^FAILED \(.*403/);
  assert.equal(run.summary[extensions[1]], 'published now');
  assert.equal(run.summary[extensions[2]], 'published now');
  assert.match(run.output, /trusted-publishing policy/);
  assert.match(run.output, /nuget\.org/);
});

test('a duplicate the index does not list yet counts as already published', async () => {
  const run = await publish({
    published: suiteBefore(),
    pushes: { [starter]: { exit: 1, output: duplicate } },
  });

  assert.equal(run.status, 0, run.output);
  assert.deepEqual(run.pushed, suite);
  assert.match(run.summary[starter], /^already published \(.*not compared/);
});

test('a package accepted without its symbol package is reported as a failure', async () => {
  const run = await publish({
    pushes: { [starter]: { exit: 1, output: `Your package was pushed.\n${forbidden}` } },
    published: suiteBefore(),
  });

  assert.equal(run.status, 1, run.output);
  assert.match(run.summary[starter], /^FAILED \(.*symbol package/);
});

test('an unexplained push failure reports what the push said', async () => {
  const run = await publish({
    published: suiteBefore(),
    pushes: { [starter]: { exit: 1, output: 'error: the connection was reset' } },
  });

  assert.equal(run.status, 1, run.output);
  assert.match(run.summary[starter], /^FAILED \(.*connection was reset/);
  assert.doesNotMatch(run.output, /trusted-publishing policy/);
});

for (const [name, versions] of [
  ['lower than what is published', ['3.0.0', '3.1.0']],
  ['not the next release', ['0.5.0']],
]) {
  test(`a version that is ${name} is refused before any push`, async () => {
    const run = await publish({ published: { [starter]: { versions } } });

    assert.equal(run.status, 1, run.output);
    assert.deepEqual(run.pushed, []);
    assert.match(run.summary[starter], /^FAILED/);
    for (const id of extensions) assert.equal(run.summary[id], 'not attempted');
  });
}

for (const [difference, id, options] of [
  ['file list', starter, { files: { [`lib/${frameworks[0]}/Extra.dll`]: 'binary' } }],
  ['dependency version', extensions[0], { dependencyVersion: '1.9.0' }],
  ['dependency asset filter', extensions[0], { dependencyExclude: 'Analyzers' }],
]) {
  test(`a published package with a different ${difference} stops the release before any push`, async () => {
    const published = {
      [starter]: releasedStarter(),
      [id]: { versions: [version], archive: nupkg(id, options) },
    };
    const run = await publish({ published });

    assert.equal(run.status, 1, run.output);
    assert.deepEqual(run.pushed, []);
    assert.match(run.summary[id], /^FAILED \(.*differs/);
  });
}

test('the signature and packaging parts nuget.org changes are not differences', async () => {
  const signed = nupkg(starter, {
    files: {
      '.signature.p7s': 'signature',
      '[Content_Types].xml': 'types',
      '_rels/.rels': 'relationships',
      'package/services/metadata/core-properties/other.psmdcp': 'properties',
    },
  });
  const run = await publish({ published: { [starter]: releasedStarter(signed) } });

  assert.equal(run.status, 0, run.output);
  assert.equal(run.summary[starter], 'already published');
});

test('a listed package that cannot be downloaded stops the release before any push', async () => {
  const run = await publish({ published: { [starter]: releasedStarter(null) } });

  assert.equal(run.status, 1, run.output);
  assert.deepEqual(run.pushed, []);
  assert.match(run.summary[starter], /^FAILED \(.*HTTP 404/);
});
