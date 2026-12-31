import assert from 'node:assert/strict';
import { execFileSync } from 'node:child_process';
import { readFileSync, readdirSync } from 'node:fs';
import { join } from 'node:path';
import test from 'node:test';

const root = process.cwd();
const contentRoot = join(root, 'src', 'content', 'docs');
const requiredPages = [
  'why-specifications.md',
  'getting-started.md',
  'defining-rules.md',
  'composition.md',
  'diagnostics.md',
  'repositories.md',
  'ef-core.md',
  'testing.md',
  'reference.md',
  'prior-art.md',
  'migrating.md',
];

function read(relativePath) {
  return readFileSync(join(root, relativePath), 'utf8');
}

const supportedEfMajors = ['10', '11'];

function packageVersions(packageId) {
  const projectPaths = execFileSync('git', ['ls-files', '*.csproj'], {
    cwd: root,
    encoding: 'utf8',
  }).trim().split(/\r?\n/).filter(Boolean);
  const escapedPackageId = packageId.replaceAll('.', '\\.');
  const packageReference = new RegExp(
    `<PackageReference\\s+Include="${escapedPackageId}"\\s+Version="([^"]+)"`,
    'g',
  );

  return projectPaths.flatMap((projectPath) =>
    [...read(projectPath).matchAll(packageReference)].map((match) => ({
      projectPath,
      version: match[1],
    })),
  );
}

test('the documentation is authored as a complete Markdown collection', () => {
  for (const page of requiredPages) {
    const markdown = readFileSync(join(contentRoot, page), 'utf8');

    assert.match(markdown, /^---\r?\n[\s\S]*?\r?\n---\r?\n/);
    assert.match(markdown, /^title:\s+.+$/m);
    assert.match(markdown, /^description:\s+.{70,}$/m);
    assert.match(markdown, /^order:\s+\d+$/m);
    assert.match(markdown, /^section:\s+.+$/m);
  }
});

test('every required documentation source is tracked by Git', () => {
  const trackedFiles = new Set(
    execFileSync('git', ['ls-files'], { cwd: root, encoding: 'utf8' })
      .split(/\r?\n/)
      .filter(Boolean)
      .map(path => path.replaceAll('\\', '/')),
  );

  const requiredTrackedFiles = [
    ...requiredPages.map(page => `src/content/docs/${page}`),
    'src/pages/docs/[...slug].astro',
  ];

  for (const path of requiredTrackedFiles) {
    assert.ok(
      trackedFiles.has(path),
      `${path} must be committed so CI can build the site`,
    );
  }
});

test('the testing guide points to representative executable contracts', () => {
  const guide = readFileSync(join(contentRoot, 'testing.md'), 'utf8');

  for (const testName of [
    'Zero_argument_rules_compose_without_parentheses',
    'Matches_short_circuits_and_from_left_to_right',
    'A_non_ef_provider_can_implement_the_contract_for_value_types',
    'Unsupported_filter_fails_before_any_select_is_executed',
    'Public_ef_adapter_api_never_returns_or_accepts_iqueryable',
  ]) {
    assert.match(guide, new RegExp(`\\b${testName}\\b`));
  }
});

test('the agreed fluent search is the generated hero example', () => {
  const homepage = read('src/pages/index.astro');
  const gettingStarted = read('src/content/docs/getting-started.md');
  const shippingExamples = read('examples/OrderFulfilment/ShippingExamples.cs');
  const heroSymbol = 'M:FluentSpecifications.Examples.OrderFulfilment.ShippingExamples.PriorityShipping|local:priorityOrders';

  assert.match(homepage, new RegExp(heroSymbol.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')));
  assert.match(gettingStarted, /\.Matching\.CanShip\.And\.HighPriority/);
  assert.match(gettingStarted, /\.Sorted\.By\.CreatedAt\.Desc/);
  assert.match(gettingStarted, /\.Then\.By\.Id\.Asc/);
  assert.match(gettingStarted, /\.Page\(2\)\.OfSize\(50\)/);
  assert.match(shippingExamples, /public static Search<Order> PriorityShipping\(\)/);
  assert.match(shippingExamples, /public static PagedSearch<Order> PriorityShippingPage\(\)/);
});

test('the repository guide documents a provider-neutral materialized boundary', () => {
  const guide = read('src/content/docs/repositories.md');

  assert.match(guide, /IReadRepository<T>/);
  assert.match(guide, /EntityFrameworkRepository<T>/);
  assert.match(guide, /does not transitively\s+include/);
  assert.match(guide, /must not expose `IQueryable`/);
  assert.match(guide, /AnyAsync\(Search<T>\).*CountAsync\(Search<T>\)/s);
  assert.match(guide, /M:FluentSpecifications\.Repositories\.Tests\.RepositoryContractTests/);
});

test('the documentation offers only versions that are on NuGet.org', () => {
  const unreleased = /\b1\.2\.0\b/;
  const pages = readdirSync(contentRoot).map(page => `src/content/docs/${page}`);

  for (const path of ['README.md', 'src/pages/index.astro', ...pages]) {
    for (const paragraph of read(path).split(/\r?\n\r?\n/).filter(text => unreleased.test(text))) {
      assert.match(
        paragraph,
        /unreleased/,
        `${path} mentions 1.2.0, which was never published, without saying so`,
      );
    }
  }
  assert.match(read('src/content/docs/getting-started.md'), /\.NET 10 and \.NET 11/);
  assert.match(read('src/content/docs/migrating.md'), /`net10\.0`\s+build/);
  for (const page of ['migrating.md', 'reference.md', 'repositories.md']) {
    assert.match(read(`src/content/docs/${page}`), /first\s+published\s+at\s+2\.0\.0/, page);
  }
});

test('every authored C# fence is bound to a Roslyn symbol in its metadata', () => {
  const authoredMarkdown = [
    join(root, 'README.md'),
    ...readdirSync(contentRoot).map(page => join(contentRoot, page)),
  ];

  for (const path of authoredMarkdown) {
    const markdown = readFileSync(path, 'utf8');
    for (const match of markdown.matchAll(/^```csharp(?<metadata>[^\r\n]*)$/gm)) {
      assert.match(
        match.groups.metadata,
        /\bsymbol="[MPTFE]:[^"\r\n]+"/,
        `${path} contains a C# fence without Roslyn symbol metadata`,
      );
    }
  }
});

test('custom-domain and deployment configuration follow the blog convention', () => {
  assert.equal(read('CNAME').trim(), 'fluent-specifications.danmarshall.dev');
  assert.equal(read('public/CNAME').trim(), 'fluent-specifications.danmarshall.dev');

  const workflow = read('.github/workflows/publish.yml');
  assert.match(workflow, /dotnet test/);
  assert.match(workflow, /npm ci/);
  assert.match(workflow, /npm test/);
  assert.match(workflow, /Pack-PackageSuite\.sh/);
  assert.match(workflow, /actions\/upload-artifact@v6/);
  assert.match(workflow, /-getProperty:PackageVersion/);
  assert.match(workflow, /peaceiris\/actions-gh-pages@v4/);
  assert.match(workflow, /destination_dir:\s*\.\/docs/);
  assert.match(workflow, /force_orphan:\s*true/);
});

test('GitHub-owned workflow actions use Node 24 runtime majors', () => {
  const requiredMajors = new Map([
    ['checkout', 'v5'],
    ['setup-dotnet', 'v5'],
    ['setup-node', 'v5'],
    ['upload-artifact', 'v6'],
    ['download-artifact', 'v7'],
  ]);
  const workflowRoot = join(root, '.github', 'workflows');
  const observedActions = new Set();

  for (const filename of readdirSync(workflowRoot)) {
    if (!filename.endsWith('.yml') && !filename.endsWith('.yaml')) {
      continue;
    }

    const workflow = readFileSync(join(workflowRoot, filename), 'utf8');
    for (const match of workflow.matchAll(
      /uses:\s*actions\/(?<action>checkout|setup-dotnet|setup-node|upload-artifact|download-artifact)@(?<major>v\d+)/g,
    )) {
      const { action, major } = match.groups;
      observedActions.add(action);
      assert.equal(
        major,
        requiredMajors.get(action),
        `${filename} must use actions/${action}@${requiredMajors.get(action)} for the Node 24 runtime`,
      );
    }
  }

  for (const action of requiredMajors.keys()) {
    assert.ok(observedActions.has(action), `the workflows must continue to use actions/${action}`);
  }
});

test('pull request validation is isolated from deployment and uses least privilege', () => {
  const workflow = read('.github/workflows/publish.yml');

  assert.match(
    workflow,
    /group:\s*fluent-spec-pages-\$\{\{ github\.workflow \}\}-\$\{\{ github\.event\.pull_request\.number \|\| github\.ref \}\}/,
  );
  assert.doesNotMatch(workflow, /group:\s*fluent-spec-pages\s*$/m);
  assert.match(workflow, /verify:[\s\S]*?permissions:\s*\n\s+contents:\s*read/);
  assert.match(workflow, /deploy:[\s\S]*?needs:\s*verify/);
  assert.match(workflow, /deploy:[\s\S]*?permissions:\s*\n\s+contents:\s*write/);
  assert.match(
    workflow,
    /deploy:[\s\S]*?if:\s*github\.event_name != 'pull_request' && github\.ref == 'refs\/heads\/main'/,
  );
});

test('NuGet publication uses the manually selected project version and trusted publishing', () => {
  const workflow = read('.github/workflows/publish-nuget.yml');
  const readme = read('README.md');
  const packageProjects = [
    ['src/FluentSpecifications.Core/FluentSpecifications.Core.csproj', 'DanMarshall.FluentSpecifications'],
    ['src/FluentSpecifications.Repositories/FluentSpecifications.Repositories.csproj', 'DanMarshall.FluentSpecifications.Repositories'],
    ['src/FluentSpecifications.Expressions/FluentSpecifications.Expressions.csproj', 'DanMarshall.FluentSpecifications.Expressions'],
    ['src/FluentSpecifications.EntityFrameworkCore/FluentSpecifications.EntityFrameworkCore.csproj', 'DanMarshall.FluentSpecifications.EntityFrameworkCore'],
  ];
  const publicBaseline = read(
    'tests/FluentSpecifications.NuGet.Tests/FluentSpecifications.NuGet.Tests.csproj',
  );

  assert.match(workflow, /workflow_dispatch:/);
  assert.match(workflow, /release_version:/);
  assert.doesNotMatch(workflow, /\n\s+push:/);
  assert.match(workflow, /if:\s*vars\.NUGET_PUBLISH_ENABLED == 'true'/);
  assert.match(workflow, /github\.ref == 'refs\/heads\/main'/);
  assert.match(workflow, /id-token:\s*write/);
  assert.match(workflow, /uses:\s*NuGet\/login@v1/);
  assert.match(workflow, /user:\s*\$\{\{ vars\.NUGET_USER \}\}/);
  assert.match(workflow, /steps\.nuget-login\.outputs\.NUGET_API_KEY/);
  for (const [path, packageId] of packageProjects) {
    const project = read(path);

    assert.match(project, /<IsPackable>true<\/IsPackable>/);
    assert.match(project, /<Version>3\.1\.0<\/Version>/);
    assert.match(project, new RegExp(`<PackageId>${packageId.replaceAll('.', '\\.')}</PackageId>`));
  }
  assert.match(workflow, /-getProperty:PackageVersion/);
  assert.match(workflow, /Pack-PackageSuite\.sh/);
  assert.equal(
    [...workflow.matchAll(/Assert-NextPackageVersion\.sh/g)].length,
    packageProjects.length,
    'every public package must pass the release gate',
  );
  assert.doesNotMatch(workflow, /VERSION_PREFIX|BASE_COMMIT_COUNT|git rev-list/);
  assert.doesNotMatch(workflow, /-p:PackageVersion=/);
  assert.match(workflow, /https:\/\/api\.nuget\.org\/v3\/index\.json/);
  assert.match(workflow, /Publish-PackageSuite\.sh/);
  assert.equal(
    [...`${workflow}${read('eng/Publish-PackageSuite.sh')}`.matchAll(/dotnet nuget push/g)].length,
    1,
    'pushing the nupkg already uploads its matching snupkg',
  );
  assert.doesNotMatch(workflow, /secrets\.NUGET_API_KEY/);
  assert.match(publicBaseline, /DanMarshall\.FluentSpecifications" Version="1\.0\.0"/);
  assert.match(readme, /select the next version explicitly/);
  assert.match(readme, /manual workflow/);
  assert.match(readme, /Trusted Publishing/);
  assert.match(readme, /short-lived OIDC/);
});

test('consolidated dependency updates remain coordinated and grouped', () => {
  const testSdk = packageVersions('Microsoft.NET.Test.Sdk');
  const efInMemory = packageVersions('Microsoft.EntityFrameworkCore.InMemory');
  const efSqlite = packageVersions('Microsoft.EntityFrameworkCore.Sqlite');
  const efRelational = packageVersions('Microsoft.EntityFrameworkCore.Relational');
  const roslyn = packageVersions('Microsoft.CodeAnalysis.CSharp');
  const packageManifest = JSON.parse(read('package.json'));
  const packageLock = JSON.parse(read('package-lock.json'));
  const dependabot = read('.github/dependabot.yml');

  assert.equal(testSdk.length, 9, 'every test project should use the shared test SDK version');
  const efReferences = [...efInMemory, ...efSqlite, ...efRelational];
  const efMajors = new Set(efReferences.map(({ version }) => version.split('.')[0]));

  assert.deepEqual([...efMajors].sort(), supportedEfMajors, 'one EF Core major per supported framework');
  for (const references of [efInMemory, efSqlite, efRelational]) {
    assert.equal(references.length, supportedEfMajors.length, 'each EF Core package is referenced once per framework');
  }
  assert.equal(roslyn.length, 3);
  assert.equal(new Set(testSdk.map(({ version }) => version)).size, 1);
  for (const major of supportedEfMajors) {
    assert.equal(
      new Set(efReferences.filter(({ version }) => version.startsWith(`${major}.`)).map(({ version }) => version)).size,
      1,
      `every EF Core ${major} package should share one version`,
    );
  }
  assert.equal(new Set(roslyn.map(({ version }) => version)).size, 1);
  assert.equal(packageManifest.overrides.esbuild, packageManifest.devDependencies.esbuild);
  assert.equal(
    packageLock.packages['node_modules/astro'].version,
    packageManifest.dependencies.astro,
  );
  assert.equal(
    packageLock.packages['node_modules/esbuild'].version,
    packageManifest.devDependencies.esbuild,
  );
  assert.match(dependabot, /groups:\s*\n\s+site-dependencies:/);
  assert.match(dependabot, /groups:\s*\n\s+test-tooling:/);
  assert.match(dependabot, /\n\s+ef-core:\s*\n\s+patterns:/);
  assert.match(dependabot, /\n\s+roslyn:\s*\n\s+patterns:/);
});

test('NuGet publication treats workflow input as data and fails closed on duplicate versions', () => {
  const workflow = read('.github/workflows/publish-nuget.yml');

  assert.match(workflow, /RELEASE_VERSION:\s*\$\{\{ inputs\.release_version \}\}/);
  assert.match(workflow, /"\$RELEASE_VERSION"/);
  assert.doesNotMatch(workflow, /run:\s*\|[\s\S]*?\$\{\{ inputs\.release_version \}\}/);
  assert.doesNotMatch(workflow, /-AllowAlreadyPublished/);
  assert.doesNotMatch(
    `${workflow}${read('eng/Publish-PackageSuite.sh')}`,
    /--skip-duplicate/,
    'a duplicate must be classified and reported, not silently turned into success',
  );
});

test('all package-producing workflows read one version and pack the coordinated suite', () => {
  for (const path of [
    '.github/workflows/publish.yml',
    '.github/workflows/publish-nuget.yml',
  ]) {
    const workflow = read(path);

    assert.match(workflow, /-getProperty:PackageVersion/);
    assert.match(workflow, /Pack-PackageSuite\.sh/);
    assert.doesNotMatch(workflow, /VERSION_PREFIX|BASE_COMMIT_COUNT|git rev-list/);
    assert.doesNotMatch(workflow, /-p:PackageVersion=/);
  }
});

test('code blocks wrap long lines instead of scrolling sideways', () => {
  const css = read('src/styles/global.css');

  assert.match(
    css,
    /\.code-window pre,\s*\.prose pre\s*{[^}]*white-space:\s*pre-wrap;[^}]*overflow-wrap:\s*anywhere;/s,
  );
});

test('the homepage and documentation shell have deliberate responsive fallbacks', () => {
  const css = read('src/styles/global.css');

  assert.match(css, /body\s*{[^}]*min-width:\s*0;/s);
  assert.match(
    css,
    /@media \(max-width:\s*62rem\)[\s\S]*?\.hero-grid,[\s\S]*?\.boundary-grid\s*{\s*grid-template-columns:\s*1fr;/,
  );
  assert.match(
    css,
    /@media \(max-width:\s*48rem\)[\s\S]*?\.docs-sidebar\s*{[^}]*overflow-x:\s*auto;/,
  );
  assert.match(css, /\.doc-article,[\s\S]*?\.prose\s*{\s*min-width:\s*0;/);
});
