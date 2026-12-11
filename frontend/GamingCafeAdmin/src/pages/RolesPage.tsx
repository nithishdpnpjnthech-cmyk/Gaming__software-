import React, { useEffect, useState } from 'react';
import { apiClient } from '../services/api';
import { readApiError } from '../services/api-error';
import { Shield, Check, X } from 'lucide-react';

interface Role {
  id: string;
  code: string;
  name: string;
  isSystemRole: boolean;
  permissions: string[];
}

interface PermissionMatrixRow {
  area: string;
  operation: string;
  backendEndpoint: string;
  superAdminAllowed: boolean;
  adminAllowed: boolean;
  staffAllowed: boolean;
  notes: string;
}

const uiRoleTitles: Record<string, string> = {
  SUPER_ADMIN: 'Owner',
  ADMIN: 'Manager',
  STAFF: 'Cashier',
};

const fallbackK04Matrix: PermissionMatrixRow[] = [
  { area: 'Customer Read & History', operation: 'List, search customers & view history', backendEndpoint: 'GET /api/customers', superAdminAllowed: true, adminAllowed: true, staffAllowed: true, notes: 'All active roles.' },
  { area: 'Customer Create & Update', operation: 'Create & edit customer profiles', backendEndpoint: 'POST/PUT /api/customers', superAdminAllowed: true, adminAllowed: true, staffAllowed: false, notes: 'Restricted to ADMIN+.' },
  { area: 'Staff Management', operation: 'List, create, edit & toggle staff', backendEndpoint: 'GET/POST/PUT /api/users, /status', superAdminAllowed: true, adminAllowed: true, staffAllowed: false, notes: 'ADMIN manages STAFF only.' },
  { area: 'Role Assignment', operation: 'Assign roles & guard SUPER_ADMIN', backendEndpoint: 'PUT /api/users/{id}/roles', superAdminAllowed: true, adminAllowed: true, staffAllowed: false, notes: 'ADMIN cannot assign ADMIN/SUPER_ADMIN; self-demotion blocked.' },
  { area: 'Tax Settings', operation: 'Update GST % & inclusive/exclusive tax', backendEndpoint: 'PUT /api/settings/billing.*', superAdminAllowed: true, adminAllowed: false, staffAllowed: false, notes: 'Writes restricted strictly to SUPER_ADMIN.' },
  { area: 'Pricing Rates & Packages', operation: 'Manage rates & packages', backendEndpoint: 'POST/PUT /api/pricing/*', superAdminAllowed: true, adminAllowed: true, staffAllowed: false, notes: 'STAFF read-only.' },
  { area: 'Business Policies', operation: 'Update cafe LAN/security policies', backendEndpoint: 'PUT /api/settings/{key}', superAdminAllowed: true, adminAllowed: false, staffAllowed: false, notes: 'Settings writes require SUPER_ADMIN; offers allow ADMIN+.' },
  { area: 'Audit Logs', operation: 'Inspect persisted audit logs', backendEndpoint: 'GET /api/devices/logs/audit', superAdminAllowed: true, adminAllowed: true, staffAllowed: false, notes: 'STAFF receives 403.' },
  { area: 'Notifications', operation: 'Personal inbox & mark read', backendEndpoint: 'GET/POST /api/notifications/*', superAdminAllowed: true, adminAllowed: true, staffAllowed: true, notes: 'Strict per-user isolation; outbox requires ADMIN+.' },
  { area: 'Financial Reports', operation: 'Revenue, branches & CSV export', backendEndpoint: 'GET /api/reports/summary,branches', superAdminAllowed: true, adminAllowed: true, staffAllowed: false, notes: 'STAFF receives 403.' },
  { area: 'Inventory Reports', operation: 'Stock, movements & retail value CSV', backendEndpoint: 'GET /api/reports/inventory', superAdminAllowed: true, adminAllowed: true, staffAllowed: false, notes: 'STAFF receives 403.' },
  { area: 'Wallet Operations', operation: 'View/debit wallet (STAFF+); top-up/refund (ADMIN+)', backendEndpoint: '/api/customers/{id}/wallet*, /wallet-debits, /wallet-refunds', superAdminAllowed: true, adminAllowed: true, staffAllowed: true, notes: 'Cash top-ups & refunds restricted to ADMIN+.' },
];

export const RolesPage: React.FC = () => {
  const [roles, setRoles] = useState<Role[]>([]);
  const [matrix, setMatrix] = useState<PermissionMatrixRow[]>(fallbackK04Matrix);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');

  useEffect(() => {
    const fetchRoles = async () => {
      setLoading(true);
      setError('');
      try {
        const res = await apiClient.get<Role[]>('/roles');
        setRoles(Array.isArray(res?.data) ? res.data : []);
        const matrixRes = await apiClient.get<PermissionMatrixRow[]>('/roles/matrix').catch(() => null);
        if (Array.isArray(matrixRes?.data) && matrixRes.data.length > 0) {
          setMatrix(matrixRes.data);
        }
      } catch (err) {
        setError(`Roles could not be loaded. ${readApiError(err).message.replace(/\.$/, '')}.`);
      } finally {
        setLoading(false);
      }
    };
    void fetchRoles();
  }, []);

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold text-white tracking-tight">Roles &amp; K04 Permission Matrix</h1>
        <p className="text-sm text-slate-400 mt-1">
          Centralized K04 authorization matrix and role definitions enforced independently on backend APIs (Owner, Manager, Cashier).
        </p>
      </div>

      {loading && <p role="status" className="text-xs text-slate-400">Loading role definitions…</p>}
      {error && <p role="alert" className="p-3 bg-rose-500/10 border border-rose-500/30 text-rose-400 text-xs rounded-lg">{error}</p>}

      <div className="grid grid-cols-1 md:grid-cols-3 gap-6">
        {roles.map((role) => (
          <div key={role.id} className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-4">
            <div className="flex items-center justify-between pb-3 border-b border-slate-800">
              <div className="flex items-center gap-2.5">
                <Shield className="w-5 h-5 text-emerald-400" />
                <div>
                  <h3 className="font-bold text-base text-white">{role.name}</h3>
                  {uiRoleTitles[role.code] && <span className="text-[11px] text-emerald-400">UI Role: {uiRoleTitles[role.code]}</span>}
                </div>
              </div>
              <span className="font-mono text-xs px-2 py-0.5 rounded bg-slate-800 text-slate-300 border border-slate-700">
                {role.code}
              </span>
            </div>

            <div className="space-y-2">
              <div className="text-xs uppercase font-semibold text-slate-500">Assigned Permissions:</div>
              <div className="space-y-1.5 max-h-72 overflow-y-auto pr-1">
                {role.permissions && role.permissions.length > 0 ? (
                  role.permissions.map((perm) => (
                    <div
                      key={perm}
                      className="flex items-center gap-2 text-xs bg-slate-950 px-3 py-1.5 rounded border border-slate-800/80 text-slate-300 font-mono"
                    >
                      <Check className="w-3.5 h-3.5 text-emerald-400 shrink-0" />
                      <span>{perm}</span>
                    </div>
                  ))
                ) : (
                  <div className="text-xs text-slate-500">No explicit permissions assigned.</div>
                )}
              </div>
            </div>
          </div>
        ))}
      </div>

      <div className="bg-slate-900 border border-slate-800 rounded-xl p-6 space-y-3 overflow-x-auto">
        <div>
          <h2 className="text-base font-bold text-white">K04 Backend &amp; UI Capability Matrix</h2>
          <p className="text-xs text-slate-400">Frontend controls mirror these rules; direct API calls enforce `[Authorize]` and role escalation checks on the server.</p>
        </div>
        <table className="w-full text-xs text-left">
          <thead className="text-slate-400 border-b border-slate-800">
            <tr>
              <th className="py-2 pr-3">Functional Area</th>
              <th className="py-2 pr-3">Endpoint / Policy</th>
              <th className="py-2 px-2 text-center">Owner (SUPER_ADMIN)</th>
              <th className="py-2 px-2 text-center">Manager (ADMIN)</th>
              <th className="py-2 px-2 text-center">Cashier (STAFF)</th>
              <th className="py-2 pl-3">Enforcement Notes</th>
            </tr>
          </thead>
          <tbody>
            {matrix.map((row, idx) => (
              <tr key={`${row.area}-${idx}`} className="border-t border-slate-800/70">
                <td className="py-2 pr-3 font-semibold text-white">{row.area}</td>
                <td className="py-2 pr-3 font-mono text-slate-400">{row.backendEndpoint}</td>
                <td className="py-2 px-2 text-center">{row.superAdminAllowed ? <Check className="w-4 h-4 text-emerald-400 inline" /> : <X className="w-4 h-4 text-rose-400 inline" />}</td>
                <td className="py-2 px-2 text-center">{row.adminAllowed ? <Check className="w-4 h-4 text-emerald-400 inline" /> : <X className="w-4 h-4 text-rose-400 inline" />}</td>
                <td className="py-2 px-2 text-center">{row.staffAllowed ? <Check className="w-4 h-4 text-emerald-400 inline" /> : <X className="w-4 h-4 text-rose-400 inline" />}</td>
                <td className="py-2 pl-3 text-slate-300">{row.notes}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </div>
  );
};
