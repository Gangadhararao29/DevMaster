import crypto from 'node:crypto';
import {execFileSync} from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import esbuild from 'esbuild';

const rootDir = path.resolve(import.meta.dirname, '..');
const distClientDir = path.join(rootDir, 'dist');
const pkgOutDir = path.join(rootDir, 'dist-win');

const nodeMajor = Number.parseInt(process.versions.node.split('.')[0] ?? '0', 10);
if (Number.isNaN(nodeMajor) || nodeMajor < 22) {
  throw new Error(
    `Node.js 22+ is required for node:sqlite and SEA packaging (detected ${process.versions.node}).`,
  );
}

const MIME_TYPES = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'application/javascript; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.ico': 'image/x-icon',
};

function collectFiles(dir, prefix = '') {
  const results = {};
  for (const entry of fs.readdirSync(dir, {withFileTypes: true})) {
    const full = path.join(dir, entry.name);
    const urlPath = `${prefix}/${entry.name}`;
    if (entry.isDirectory()) {
      Object.assign(results, collectFiles(full, urlPath));
    } else if (entry.isFile()) {
      const ext = path.extname(entry.name).toLowerCase();
      results[urlPath] = {
        mimeType: MIME_TYPES[ext] ?? 'application/octet-stream',
        base64: fs.readFileSync(full).toString('base64'),
      };
    }
  }
  return results;
}

function sha256File(filePath) {
  const hash = crypto.createHash('sha256');
  hash.update(fs.readFileSync(filePath));
  return hash.digest('hex');
}

fs.rmSync(pkgOutDir, {recursive: true, force: true});
fs.mkdirSync(pkgOutDir, {recursive: true});

console.log('1. Building React + Vite frontend...');
const npxCmd = process.platform === 'win32' ? 'npx.cmd' : 'npx';
execFileSync(npxCmd, ['vite', 'build'], {
  cwd: rootDir,
  stdio: 'inherit',
  shell: process.platform === 'win32',
});

console.log('2. Embedding built frontend assets into standalone CJS bundle...');
const embeddedAssets = collectFiles(distClientDir);
const generatedEntryPath = path.join(pkgOutDir, 'entry-embedded.ts');
fs.writeFileSync(
  generatedEntryPath,
  [
    `import {registerEmbeddedAssets} from '../src/DevDoctor.App/localServer.ts';`,
    `import {runCli} from '../src/DevDoctor.Cli/cliRunner.ts';`,
    `registerEmbeddedAssets(${JSON.stringify(embeddedAssets)});`,
    `runCli(process.argv)`,
    `  .then((code) => { process.exitCode = code; })`,
    `  .catch((err) => { console.error(err); process.exitCode = 1; });`,
  ].join('\n'),
  'utf8',
);

const bundlePath = path.join(pkgOutDir, 'devdoctor.cjs');
await esbuild.build({
  entryPoints: [generatedEntryPath],
  bundle: true,
  platform: 'node',
  target: 'node22',
  format: 'cjs',
  outfile: bundlePath,
  external: ['node:sqlite'],
  banner: {
    js: '/* Dev Doctor Standalone Bundle */',
  },
});
fs.rmSync(generatedEntryPath, {force: true});

console.log('3. Generating Node.js Single Executable Application (SEA) prep blob...');
const seaConfigPath = path.join(pkgOutDir, 'sea-config.json');
const seaBlobPath = path.join(pkgOutDir, 'sea-prep.blob');
fs.writeFileSync(
  seaConfigPath,
  JSON.stringify(
    {
      main: 'devdoctor.cjs',
      output: 'sea-prep.blob',
      disableExperimentalSEAWarning: true,
      useSnapshot: false,
      useCodeCache: false,
    },
    null,
    2,
  ),
  'utf8',
);

execFileSync(process.execPath, ['--experimental-sea-config', seaConfigPath], {
  cwd: pkgOutDir,
  stdio: 'inherit',
});

console.log('4. Writing Windows .bat launcher, .exe injector, and release scripts...');
fs.writeFileSync(
  path.join(pkgOutDir, 'devdoctor.bat'),
  [
    '@echo off',
    'setlocal',
    'set "SCRIPT_DIR=%~dp0"',
    'if exist "%SCRIPT_DIR%devdoctor.exe" (',
    '  "%SCRIPT_DIR%devdoctor.exe" %*',
    ') else (',
    '  node "%SCRIPT_DIR%devdoctor.cjs" %*',
    ')',
  ].join('\r\n') + '\r\n',
  'utf8',
);

fs.writeFileSync(
  path.join(pkgOutDir, 'build-exe.bat'),
  [
    '@echo off',
    'setlocal',
    'REM Builds self-contained devdoctor.exe on Windows using Node.js 22+ and postject',
    'set "SCRIPT_DIR=%~dp0"',
    'set "NODE_BIN=%ProgramFiles%\\nodejs\\node.exe"',
    'if not exist "%NODE_BIN%" (',
    '  for /f "delims=" %%I in (\'where node 2^>nul\') do set "NODE_BIN=%%I" & goto :found_node',
    ')',
    ':found_node',
    'if not exist "%NODE_BIN%" (',
    '  echo Node.js 22+ executable not found. Install Node.js 22+ before building devdoctor.exe.',
    '  exit /b 1',
    ')',
    'copy /Y "%NODE_BIN%" "%SCRIPT_DIR%devdoctor.exe" >nul',
    'call npx --yes postject "%SCRIPT_DIR%devdoctor.exe" NODE_SEA_BLOB "%SCRIPT_DIR%sea-prep.blob" --sentinel-fuse NODE_SEA_FUSE_fce680ab2cc467b6e072b8b5df1996b2',
    'if errorlevel 1 exit /b 1',
    'echo Running standalone executable smoke checks...',
    '"%SCRIPT_DIR%devdoctor.exe" --help >nul',
    'if errorlevel 1 exit /b 1',
    '"%SCRIPT_DIR%devdoctor.exe" scan --offline --json >nul',
    'if errorlevel 1 exit /b 1',
    'powershell -NoProfile -Command "Get-FileHash \'%SCRIPT_DIR%devdoctor.exe\' -Algorithm SHA256 | ForEach-Object { ($_.Hash.ToLower() + \'  devdoctor.exe\') } | Out-File -FilePath \'%SCRIPT_DIR%SHA256SUMS.exe.txt\' -Encoding ascii"',
    'powershell -NoProfile -Command "Compress-Archive -Force -Path \'%SCRIPT_DIR%devdoctor.exe\',\'%SCRIPT_DIR%devdoctor.bat\',\'%SCRIPT_DIR%SHA256SUMS.exe.txt\' -DestinationPath \'%SCRIPT_DIR%devdoctor-win-x64.zip\'"',
    'echo Created and verified devdoctor.exe + devdoctor-win-x64.zip',
  ].join('\r\n') + '\r\n',
  'utf8',
);

console.log('5. Writing SHA-256 checksums and packaging manifest...');
const artifactNames = [
  'devdoctor.cjs',
  'sea-prep.blob',
  'sea-config.json',
  'devdoctor.bat',
  'build-exe.bat',
];

const checksumLines = [];
const artifactChecksums = {};
for (const name of artifactNames) {
  const full = path.join(pkgOutDir, name);
  const digest = sha256File(full);
  artifactChecksums[name] = digest;
  checksumLines.push(`${digest}  ${name}`);
}

fs.writeFileSync(path.join(pkgOutDir, 'SHA256SUMS.txt'), `${checksumLines.join('\n')}\n`, 'utf8');
fs.writeFileSync(
  path.join(pkgOutDir, 'packaging-manifest.json'),
  JSON.stringify(
    {
      generatedAt: new Date().toISOString(),
      nodeVersion: process.versions.node,
      hostPlatform: process.platform,
      embeddedAssetCount: Object.keys(embeddedAssets).length,
      nativeModulesExternal: ['node:sqlite'],
      artifacts: artifactChecksums,
      windowsExecutableNote:
        'Run build-exe.bat on Windows with Node.js 22+ to inject sea-prep.blob into devdoctor.exe, verify --help/scan, and build devdoctor-win-x64.zip.',
    },
    null,
    2,
  ),
  'utf8',
);

console.log(
  `Packaged standalone bundle (${Object.keys(embeddedAssets).length} embedded assets), SEA blob, launchers, and SHA256SUMS.txt in ${pkgOutDir}`,
);
