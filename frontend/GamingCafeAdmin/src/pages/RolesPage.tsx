import React, { useEffect, useState } from 'react';
import { apiClient } from '../services/api';
import { readApiError } from '../services/api-error';
import { Shield, Check } from 'lucide-react';

interface Role {
  id: string;
  code: string;
  name: string;
  isSystemRole: boolean;
  permissions: string[];
}

const uiRoleTitles: Record<string, string> = {
  SUPER_ADMIN: 'Owner',
  ADMIN: 'Manager',
  STAFF: 'Cashier',
};

export const RolesPage: React.FC = () => {
  const [roles, setRoles] = useState<Role[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');

  useEffect(() => {
    const fetchRoles = async () => {
      setLoading(true);
      setError('');
      try {
        const res = await apiClient.get<Role[]>('/roles');
        setRoles(res.data);
      } catch (err) {
        setError(readApiError(err).message || 'Could not load roles.');
      } finally {
        setLoading(false);
      }
    };
    void fetchRoles();
  }, []);

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-2xl font-bold text-white tracking-tight">Roles &amp; Capability Permissions</h1>
        <p className="text-sm text-slate-400 mt-1">
          Review the granular security matrix and role authorization definitions (Owner, Manager, Cashier).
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
    </div>
  );
};
