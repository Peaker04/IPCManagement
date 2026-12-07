import { describe, it, expect, vi } from 'vitest';
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import ts from 'typescript';

const API_DIR = path.resolve(__dirname, '../api');
const TESTS_DIR = path.resolve(__dirname);
const FRONTEND_DIR = path.resolve(__dirname, '../..');
const REPO_ROOT = path.resolve(FRONTEND_DIR, '..');

const BANNED_PATTERNS = [
  /\bgetBaseline\w*\b/,
  /\bBASELINE_\w*\b/,
  /\bmock\w*\b/i,
  /\bfallback\b/i,
  /['"]NL-THIT-01['"]/,
  /['"]BG-260921-01['"]/,
  /['"]Trần Văn B['"]/,
  /['"]Nguyễn Văn A['"]/,
  /['"]sup-1['"]/,
  /['"]wh-1['"]/,
];

const TA1_BANNED_TEST_TOKENS = [
  "'TRIGGER_VARIANCE'",
  '"TRIGGER_VARIANCE"',
  "'DAILY_LINEAGE_READY'",
  '"DAILY_LINEAGE_READY"',
  "'LEGACY_DAILY_DECOMPOSITION_MISSING'",
  '"LEGACY_DAILY_DECOMPOSITION_MISSING"',
  "'mock-admin-token'",
  '"mock-admin-token"',
];

const TRANSPORT_IDENTIFIERS = new Set([
  'apiClient',
  'apiClientWithMeta',
  'downloadAuthenticatedFile',
  'fetch',
]);

function getPropertyNameText(name: ts.PropertyName | undefined): string {
  if (!name) return '<anonymous>';
  if (ts.isIdentifier(name) || ts.isStringLiteral(name) || ts.isNumericLiteral(name)) {
    return name.text;
  }
  return name.getText();
}

function collectAstViolationsForApiFile(fileName: string, content: string): string[] {
  const violations: string[] = [];
  const sourceFile = ts.createSourceFile(fileName, content, ts.ScriptTarget.Latest, true, ts.ScriptKind.TS);

  const inspectCatchClause = (catchNode: ts.CatchClause) => {
    const checkReturn = (node: ts.Node) => {
      if (ts.isReturnStatement(node) && node.expression) {
        const expr = node.expression;
        if (
          ts.isObjectLiteralExpression(expr) ||
          ts.isArrayLiteralExpression(expr) ||
          expr.kind === ts.SyntaxKind.TrueKeyword ||
          (ts.isCallExpression(expr) && /baseline|mock|fallback/i.test(expr.expression.getText(sourceFile)))
        ) {
          violations.push(`${fileName}: CatchClause returns synthetic fallback value: ${node.getText(sourceFile)}`);
        }
      }
      ts.forEachChild(node, checkReturn);
    };
    ts.forEachChild(catchNode.block, checkReturn);
  };

  const inspectApiObject = (apiName: string, objLiteral: ts.ObjectLiteralExpression) => {
    const siblingMethods = new Set<string>();
    for (const prop of objLiteral.properties) {
      if ((ts.isMethodDeclaration(prop) || ts.isPropertyAssignment(prop)) && prop.name) {
        siblingMethods.add(getPropertyNameText(prop.name));
      }
    }

    for (const prop of objLiteral.properties) {
      if (!ts.isMethodDeclaration(prop) && !ts.isPropertyAssignment(prop)) continue;
      const memberName = getPropertyNameText(prop.name);
      const bodyNode = ts.isMethodDeclaration(prop) ? prop.body : prop.initializer;
      if (!bodyNode) continue;

      let callsTransport = false;
      let callsSiblingOrOtherApi = false;
      let buildsApiUrl = false;

      if (memberName.endsWith('Url')) {
        if (ts.isArrowFunction(bodyNode) && !ts.isBlock(bodyNode.body)) {
          if (bodyNode.body.getText(sourceFile).includes('/api/')) buildsApiUrl = true;
        }
      }
      const visitBody = (node: ts.Node) => {
        if (ts.isCallExpression(node)) {
          const callee = node.expression;
          if (ts.isIdentifier(callee) && TRANSPORT_IDENTIFIERS.has(callee.text)) {
            callsTransport = true;
          } else if (ts.isPropertyAccessExpression(callee)) {
            const target = callee.expression;
            const method = callee.name.text;
            if (target.kind === ts.SyntaxKind.ThisKeyword && siblingMethods.has(method)) {
              callsSiblingOrOtherApi = true;
            } else if (ts.isIdentifier(target) && (target.text.endsWith('Api') || TRANSPORT_IDENTIFIERS.has(target.text))) {
              callsSiblingOrOtherApi = true;
            }
          }
        }
        if (memberName.endsWith('Url') && ts.isReturnStatement(node) && node.expression) {
          const retText = node.expression.getText(sourceFile);
          if (retText.includes('/api/')) buildsApiUrl = true;
        }
        ts.forEachChild(node, visitBody);
      };
      ts.forEachChild(bodyNode, visitBody);

      if (!callsTransport && !callsSiblingOrOtherApi && !buildsApiUrl) {
        violations.push(`${fileName}: ${apiName}.${memberName} does not invoke apiClient/fetch or a sibling *Api transport method.`);
      }
    }
  };

  const walk = (node: ts.Node) => {
    if (ts.isCatchClause(node)) {
      inspectCatchClause(node);
    }
    if (
      ts.isVariableDeclaration(node) &&
      ts.isIdentifier(node.name) &&
      node.name.text.endsWith('Api') &&
      node.initializer &&
      ts.isObjectLiteralExpression(node.initializer)
    ) {
      inspectApiObject(node.name.text, node.initializer);
    }
    ts.forEachChild(node, walk);
  };

  ts.forEachChild(sourceFile, walk);
  return violations;
}

describe('Rule TA-5 & TA-1: Zero Fake API Data & Anti-Bogus Verification Gate', () => {
  it('strictly forbids fake baseline generators, mock seeds, or synthetic catch fallbacks in src/api/*.ts via TypeScript AST', () => {
    const apiFiles = fs
      .readdirSync(API_DIR)
      .filter((file: string) => file.endsWith('.ts') && !file.endsWith('.test.ts') && file !== 'client.ts');

    expect(apiFiles.length).toBeGreaterThanOrEqual(10);

    for (const file of apiFiles) {
      const filePath = path.join(API_DIR, file);
      const content = fs.readFileSync(filePath, 'utf-8');

      for (const pattern of BANNED_PATTERNS) {
        const match = content.match(pattern);
        expect(match, `File ${file} contains banned fake data pattern: ${pattern}`).toBeNull();
      }

      const astViolations = collectAstViolationsForApiFile(file, content);
      expect(astViolations, `AST violations in ${file}:\n${astViolations.join('\n')}`).toEqual([]);
    }
  });

  it('forbids retired TA-1 fake tokens and non-Admin wildcard permissions in src/__tests__ and tests/browser', () => {
    const dirsToScan = [TESTS_DIR, path.resolve(FRONTEND_DIR, 'tests/browser')];
    const testFiles = dirsToScan.flatMap((dir) =>
      fs.existsSync(dir)
        ? fs
            .readdirSync(dir)
            .filter((file: string) => (file.endsWith('.ts') || file.endsWith('.tsx')) && file !== 'ZeroFakeApiAndTestAuditGuard.test.ts')
            .map((file: string) => path.join(dir, file))
        : []
    );

    expect(testFiles.length).toBeGreaterThan(10);

    for (const fullPath of testFiles) {
      const file = path.relative(FRONTEND_DIR, fullPath);
      const content = fs.readFileSync(fullPath, 'utf-8');
      for (const token of TA1_BANNED_TEST_TOKENS) {
        expect(content.includes(token), `Test file ${file} contains retired TA-1 token ${token}`).toBe(false);
      }

      const sourceFile = ts.createSourceFile(file, content, ts.ScriptTarget.Latest, true, file.endsWith('.tsx') ? ts.ScriptKind.TSX : ts.ScriptKind.TS);
      const walk = (node: ts.Node) => {
        if (ts.isObjectLiteralExpression(node)) {
          let isNonAdmin = false;
          let hasWildcardPerms = false;
          for (const prop of node.properties) {
            if (!ts.isPropertyAssignment(prop) || !prop.name) continue;
            const key = getPropertyNameText(prop.name);
            const val = prop.initializer.getText(sourceFile).trim();
            if (key === 'isAdminFullAccess' && val === 'false') isNonAdmin = true;
            if (key === 'roleCode' && !['ADMIN', 'Admin'].includes(val.replace(/['"]/g, ''))) isNonAdmin = true;
            if (key === 'permissions' && /^\[\s*['"]\*['"]\s*\]$/.test(val)) hasWildcardPerms = true;
          }
          expect(isNonAdmin && hasWildcardPerms, `${file} pairs non-Admin role with wildcard permissions: ['*']`).toBe(false);
        }
        ts.forEachChild(node, walk);
      };
      ts.forEachChild(sourceFile, walk);
    }
  });

  it('allows explicit test-level fetch handlers for both 200 OK and 500 error responses without triggering unexpected network failure', async () => {
    const spy = vi
      .spyOn(globalThis, 'fetch')
      .mockResolvedValueOnce(
        new Response(JSON.stringify({ success: true, data: { id: 'ok-1' } }), {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      )
      .mockResolvedValueOnce(
        new Response(JSON.stringify({ success: false, message: 'Server error' }), {
          status: 500,
          headers: { 'Content-Type': 'application/json' },
        }),
      );

    const res200 = await fetch('/api/explicit-allowed-success', { method: 'GET' });
    expect(res200.status).toBe(200);
    const res500 = await fetch('/api/explicit-allowed-error', { method: 'POST' });
    expect(res500.status).toBe(500);
    expect(spy).toHaveBeenCalledTimes(2);
  });

  it('fails closed on caught unexpected fetch and keeps fail-closed boundary across restoreAllMocks and unstubAllGlobals', () => {
    const tmpDir = fs.mkdtempSync(path.join(FRONTEND_DIR, '.vitest-t5-canary-'));
    const fixtureTestPath = path.join(tmpDir, 'unexpected-network-canary.test.ts');
    const fixtureConfigPath = path.join(tmpDir, 'vitest.canary.config.ts');
    const setupFilePath = path.resolve(FRONTEND_DIR, 'src/test/setup.ts').replace(/\\/g, '/');
    const srcAliasPath = path.resolve(FRONTEND_DIR, 'src').replace(/\\/g, '/');
    const normalizedFixtureTest = path.relative(FRONTEND_DIR, fixtureTestPath).replace(/\\/g, '/');

    try {
      fs.writeFileSync(
        fixtureTestPath,
        `import { describe, it, vi } from 'vitest';

describe('T5 fail-closed network canary', () => {
  it('swallows unexpected fetch rejection but still fails the test at teardown', async () => {
    try {
      await fetch('http://invalid.ipc.test/api/unexpected-caught-canary', { method: 'POST' });
    } catch {
      // Intentionally swallowed by caller
    }
  });

  it('cannot uncover native fetch via restoreAllMocks or unstubAllGlobals', async () => {
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
    try {
      await fetch('http://invalid.ipc.test/api/post-restore-canary', { method: 'DELETE' });
    } catch {
      // Intentionally swallowed by caller
    }
  });
});
`,
        'utf-8',
      );

      fs.writeFileSync(
        fixtureConfigPath,
        `import { defineConfig } from 'vitest/config';

export default defineConfig({
  root: '${FRONTEND_DIR.replace(/\\/g, '/')}',
  resolve: {
    alias: {
      '@': '${srcAliasPath}',
    },
  },
  test: {
    environment: 'jsdom',
    maxWorkers: 1,
    setupFiles: ['${setupFilePath}'],
    include: ['${normalizedFixtureTest}'],
  },
});
`,
        'utf-8',
      );

      const vitestCli = path.resolve(REPO_ROOT, 'node_modules/vitest/vitest.mjs');
      const result = spawnSync(
        process.execPath,
        [vitestCli, 'run', '--config', fixtureConfigPath, '--no-file-parallelism', '--pool=vmThreads', '--reporter=verbose'],
        {
          cwd: FRONTEND_DIR,
          encoding: 'utf-8',
          timeout: 15000,
          env: {
            ...process.env,
            CI: 'true',
          },
        },
      );

      const combinedOutput = `${result.stdout ?? ''}\n${result.stderr ?? ''}`;
      expect(result.error).toBeUndefined();
      expect(result.status).not.toBe(0);
      expect(combinedOutput).toContain('POST http://invalid.ipc.test/api/unexpected-caught-canary');
      expect(combinedOutput).toContain('DELETE http://invalid.ipc.test/api/post-restore-canary');
    } finally {
      try {
        for (const entry of fs.readdirSync(tmpDir)) {
          fs.unlinkSync(path.join(tmpDir, entry));
        }
        fs.rmdirSync(tmpDir);
      } catch {
        fs.rmSync(tmpDir, { recursive: true, force: true, maxRetries: 10, retryDelay: 100 });
      }
    }
  });
});
