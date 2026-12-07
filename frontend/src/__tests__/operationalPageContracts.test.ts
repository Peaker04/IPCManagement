import { describe, it, expect } from 'vitest';
import fs from 'node:fs';
import path from 'node:path';
import { CANONICAL_ROUTES } from '../routes/routeRegistry';

const FRONTEND_DIR = path.resolve(__dirname, '../..');
const REPO_ROOT = path.resolve(FRONTEND_DIR, '..');
const TABLE_CONTRACTS_PATH = path.join(REPO_ROOT, 'docs', 'table-contracts.json');

interface TableContractEntry {
  id: string;
  route: string;
  surface: string;
  file: string;
  type: string;
  grain: string;
  rowKey: string;
  owner: string;
  pagination: string;
  primaryStatus: string;
}

describe('Operational Page & Table Contract Parity (Layer 2 & Layer 4 Gate)', () => {
  it('defines all 14 canonical routes with unique paths, FR codes, modes, and valid leaves', () => {
    expect(CANONICAL_ROUTES).toHaveLength(14);

    const seenPaths = new Set<string>();
    const seenLeafIds = new Set<string>();

    for (const route of CANONICAL_ROUTES) {
      expect(route.path.startsWith('/')).toBe(true);
      expect(seenPaths.has(route.path), `Duplicate route path: ${route.path}`).toBe(false);
      seenPaths.add(route.path);

      expect(route.title.trim().length).toBeGreaterThan(0);
      expect(route.frCode).toMatch(/^FR-[A-Z]+$/);
      expect(route.modes.length).toBeGreaterThan(0);

      for (const leaf of route.leaves ?? []) {
        expect(seenLeafIds.has(leaf.id), `Duplicate route leaf id: ${leaf.id}`).toBe(false);
        seenLeafIds.add(leaf.id);
        expect(leaf.to.startsWith(route.path)).toBe(true);
        expect(leaf.label.trim().length).toBeGreaterThan(0);
        if (leaf.readiness !== 'BLOCKED') {
          expect(leaf.capabilityIds.length).toBeGreaterThan(0);
        } else {
          expect(Array.isArray(leaf.capabilityIds)).toBe(true);
        }
        expect(leaf.modes.length).toBeGreaterThan(0);
      }
    }
  });

  it('keeps every docs/table-contracts.json owner file existing on disk and bound to a canonical route', () => {
    const raw = JSON.parse(fs.readFileSync(TABLE_CONTRACTS_PATH, 'utf-8')) as {
      version: number;
      contracts: TableContractEntry[];
    };

    expect(Array.isArray(raw.contracts)).toBe(true);
    expect(raw.contracts.length).toBeGreaterThanOrEqual(12);

    const canonicalPaths = new Set(CANONICAL_ROUTES.map((route) => route.path));
    const seenContractIds = new Set<string>();

    for (const contract of raw.contracts) {
      expect(seenContractIds.has(contract.id), `Duplicate table contract id: ${contract.id}`).toBe(false);
      seenContractIds.add(contract.id);
      expect(canonicalPaths.has(contract.route), `Contract ${contract.id} points to unknown route ${contract.route}`).toBe(true);

      const ownerPath = path.join(REPO_ROOT, contract.file);
      expect(fs.existsSync(ownerPath), `Missing table contract owner file: ${contract.file}`).toBe(true);
      expect(contract.rowKey.trim().length).toBeGreaterThan(0);
      expect(contract.owner.trim().length).toBeGreaterThan(0);
    }
  });
});
