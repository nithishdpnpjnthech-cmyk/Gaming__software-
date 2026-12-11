import React, { useCallback, useEffect, useState } from 'react';
import { apiClient } from '../services/api';
import { readApiError } from '../services/api-error';
import { useLatestRequest } from '../hooks/useLatestRequest';
import { useAuth } from '../contexts/AuthContext';
import { ModalFrame } from '../components/ModalFrame';
import { BranchSummary, User } from '../types';
import { ChevronLeft, ChevronRight, Search, UserPlus, Shield, Pencil } from 'lucide-react';

const roleLabels: Record<string, string> = {
  SUPER_ADMIN: 'SUPER_ADMIN (Owner)',
  ADMIN: 'ADMIN (Manager)',
  STAFF: 'STAFF (Cashier)',
};

const emailPattern = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

function readTotalCountHeader(headers: unknown): number | null {
  const raw = (headers as Record<string, unknown> | undefined)?.['x-total-count'];
  if (raw === undefined || raw === null || raw === '') return null;
  const parsed = Number(raw);
  return Number.isFinite(parsed) && parsed >= 0 ? parsed : null;
}

/** The signed-in user, or undefined when the page is rendered without an AuthProvider. */
function useCurrentUser() {
  try {
    return useAuth().user;
  } catch {
    return undefined;
  }
}

export const UsersPage: React.FC = () => {
  const currentUser = useCurrentUser();
  const isSuperAdmin = currentUser?.roles?.includes('SUPER_ADMIN') ?? false;
  // The route is already admin-only and the API enforces every write; the UI only hides what a known STAFF user cannot do.
  const canManageUsers = !currentUser || isSuperAdmin || (currentUser.roles?.includes('ADMIN') ?? false);
  const [users, setUsers] = useState<User[]>([]);
  const [branches, setBranches] = useState<BranchSummary[]>([]);
  const [totalUsers, setTotalUsers] = useState<number | null>(null);
  const [searchQuery, setSearchQuery] = useState('');
  const [roleFilter, setRoleFilter] = useState('');
  const [statusFilter, setStatusFilter] = useState<'ALL' | 'ACTIVE' | 'INACTIVE'>('ALL');
  const [sortOption, setSortOption] = useState<'username:asc' | 'username:desc' | 'created:desc' | 'email:asc'>('username:asc');
  const [offset, setOffset] = useState(0);
  const [pageSize, setPageSize] = useState(25);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [loadError, setLoadError] = useState('');
  const [feedback, setFeedback] = useState('');
  const [showAddModal, setShowAddModal] = useState(false);
  const [newUsername, setNewUsername] = useState('');
  const [newEmail, setNewEmail] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [newRole, setNewRole] = useState('STAFF');
  const [newBranchId, setNewBranchId] = useState('');
  const [error, setError] = useState('');
  const [editing, setEditing] = useState<User | null>(null);
  const [editEmail, setEditEmail] = useState('');
  const [editRole, setEditRole] = useState('STAFF');
  const [editBranchId, setEditBranchId] = useState('');
  const [editActive, setEditActive] = useState(true);
  const [editError, setEditError] = useState('');

  const beginRequest = useLatestRequest();

  // Rebuilt only when the filters, sort or paging change, so the effect below runs exactly then. The signal cancels the
  // request when the filters move on; the ticket also covers the refreshes after adding, editing or deactivating a user
  // (those pass no signal), so whichever load started last is the one shown.
  const fetchUsers = useCallback(async (signal?: AbortSignal) => {
    const isCurrent = beginRequest();
    setLoading(true);
    setLoadError('');
    try {
      const [sortBy, sortDir] = sortOption.split(':');
      const params: Record<string, string | number | boolean> = {
        offset,
        limit: pageSize,
      };
      if (searchQuery.trim()) params.search = searchQuery.trim();
      if (roleFilter) params.role = roleFilter;
      if (statusFilter !== 'ALL') params.isActive = statusFilter === 'ACTIVE';
      if (sortOption !== 'username:asc') {
        params.sortBy = sortBy;
        params.sortDir = sortDir;
      }
      const [res, branchResponse] = await Promise.all([
        apiClient.get<User[]>('/users', { params, signal }),
        apiClient.get<BranchSummary[]>('/branches', { signal }).catch(() => ({ data: [] as BranchSummary[] })),
      ]);
      if (!isCurrent()) return;
      setUsers(Array.isArray(res.data) ? res.data : []);
      setBranches(branchResponse.data);
      setNewBranchId(current => current || branchResponse.data[0]?.id || '');
      setTotalUsers(readTotalCountHeader(res.headers));
    } catch (err) {
      if (isCurrent() && !signal?.aborted) {
        setLoadError(`Users could not be loaded. ${readApiError(err).message.replace(/\.$/, '')}.`);
      }
    } finally {
      if (isCurrent() && !signal?.aborted) {
        setLoading(false);
      }
    }
  }, [beginRequest, searchQuery, roleFilter, statusFilter, sortOption, offset, pageSize]);

  useEffect(() => {
    const controller = new AbortController();
    void fetchUsers(controller.signal);
    return () => controller.abort();
  }, [fetchUsers]);

  const canModifyTarget = (target: User) =>
    isSuperAdmin || !target.roles?.some(r => r === 'SUPER_ADMIN' || r === 'ADMIN');

  const handleCreateUser = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');
    setFeedback('');
    const username = newUsername.trim();
    const email = newEmail.trim();
    if (username.length < 3) {
      setError('Username must be at least 3 characters.');
      return;
    }
    if (email && !emailPattern.test(email)) {
      setError('Enter a valid email address.');
      return;
    }
    if (newPassword.length < 8) {
      setError('Password must be at least 8 characters.');
      return;
    }

    setSaving(true);
    try {
      await apiClient.post('/users', {
        username,
        email: email || null,
        password: newPassword,
        roles: [newRole],
        branchId: newBranchId || undefined,
      });
      setShowAddModal(false);
      setNewUsername('');
      setNewEmail('');
      setNewPassword('');
      setNewRole('STAFF');
      setFeedback(`User ${username} created.`);
      await fetchUsers();
    } catch (err) {
      setError(readApiError(err).message || 'Failed to create user');
    } finally {
      setSaving(false);
    }
  };

  const openEdit = (target: User) => {
    setEditing(target);
    setEditEmail(target.email ?? '');
    setEditRole(target.roles?.[0] || 'STAFF');
    setEditBranchId(target.branchId || branches[0]?.id || '');
    setEditActive(target.isActive);
    setEditError('');
    setFeedback('');
  };

  const handleUpdateUser = async (e: React.FormEvent) => {
    e.preventDefault();
    if (!editing) return;
    setEditError('');
    setFeedback('');
    const email = editEmail.trim();
    if (email && !emailPattern.test(email)) {
      setEditError('Enter a valid email address.');
      return;
    }

    setSaving(true);
    try {
      await apiClient.put(`/users/${editing.id}`, {
        email: email || '',
        isActive: editActive,
        roles: [editRole],
        branchId: editBranchId || undefined,
      });
      const updatedUsername = editing.username;
      setEditing(null);
      setFeedback(`Updated ${updatedUsername}.`);
      await fetchUsers();
    } catch (err) {
      setEditError(readApiError(err).message || 'Failed to update user.');
    } finally {
      setSaving(false);
    }
  };

  const handleToggleActive = async (target: User) => {
    setLoadError('');
    setFeedback('');
    setSaving(true);
    try {
      await apiClient.put(`/users/${target.id}/status`, !target.isActive);
      setFeedback(`${target.username} ${!target.isActive ? 'activated' : 'deactivated'}.`);
      await fetchUsers();
    } catch (err) {
      setLoadError(readApiError(err).message || 'Could not update account status.');
    } finally {
      setSaving(false);
    }
  };

  return (
    <div className="space-y-6">
      <div className="flex items-center justify-between">
        <div>
          <h1 className="text-2xl font-bold text-white tracking-tight">Staff &amp; Admin User Management</h1>
          <p className="text-sm text-slate-400 mt-1">
            Manage staff and administrative accounts, role assignments (Owner / Manager / Cashier), and access status.
          </p>
        </div>
        {canManageUsers && (
          <button
            type="button"
            aria-label="Add Administrator"
            onClick={() => { setError(''); setShowAddModal(true); }}
            className="flex items-center gap-2 px-4 py-2.5 rounded-lg bg-emerald-600 hover:bg-emerald-500 text-white text-xs font-semibold shadow-lg shadow-emerald-950/40"
          >
            <UserPlus className="w-4 h-4" />
            Add Staff / Admin
          </button>
        )}
      </div>

      {loadError && <p role="alert" className="p-3 bg-rose-500/10 border border-rose-500/30 text-rose-400 text-xs rounded-lg">{loadError}</p>}
      {feedback && <p role="status" className="p-3 bg-emerald-500/10 border border-emerald-500/30 text-emerald-400 text-xs rounded-lg">{feedback}</p>}

      <div className="flex flex-wrap items-center gap-3 text-xs">
        <label className="relative flex-1 min-w-[200px]">
          <span className="sr-only">Search staff</span>
          <Search className="w-3.5 h-3.5 text-slate-500 absolute left-3 top-1/2 -translate-y-1/2" aria-hidden="true" />
          <input
            aria-label="Search staff"
            type="search"
            value={searchQuery}
            onChange={(e) => { setSearchQuery(e.target.value); setOffset(0); }}
            placeholder="Search username or email"
            className="w-full pl-9 pr-3 py-2 rounded-lg bg-slate-900 border border-slate-800 text-xs text-white placeholder:text-slate-500"
          />
        </label>
        <label className="flex items-center gap-2 text-slate-400">
          Role
          <select
            aria-label="Filter by role"
            value={roleFilter}
            onChange={(e) => { setRoleFilter(e.target.value); setOffset(0); }}
            className="px-2.5 py-2 rounded-lg bg-slate-900 border border-slate-800 text-xs text-white"
          >
            <option value="">All</option>
            <option value="SUPER_ADMIN">Owner</option>
            <option value="ADMIN">Manager</option>
            <option value="STAFF">Cashier</option>
          </select>
        </label>
        <label className="flex items-center gap-2 text-slate-400">
          Status
          <select
            aria-label="Filter by status"
            value={statusFilter}
            onChange={(e) => { setStatusFilter(e.target.value as 'ALL' | 'ACTIVE' | 'INACTIVE'); setOffset(0); }}
            className="px-2.5 py-2 rounded-lg bg-slate-900 border border-slate-800 text-xs text-white"
          >
            <option value="ALL">All</option>
            <option value="ACTIVE">ACTIVE</option>
            <option value="INACTIVE">DEACTIVATED</option>
          </select>
        </label>
        <label className="flex items-center gap-2 text-slate-400">
          Sort
          <select
            aria-label="Sort staff"
            value={sortOption}
            onChange={(e) => { setSortOption(e.target.value as 'username:asc' | 'username:desc' | 'created:desc' | 'email:asc'); setOffset(0); }}
            className="px-2.5 py-2 rounded-lg bg-slate-900 border border-slate-800 text-xs text-white"
          >
            <option value="username:asc">Username (A-Z)</option>
            <option value="username:desc">Username (Z-A)</option>
            <option value="email:asc">Email (A-Z)</option>
            <option value="created:desc">Newest first</option>
          </select>
        </label>
        <label className="flex items-center gap-2 text-slate-400">
          Page size
          <select
            aria-label="Staff page size"
            value={pageSize}
            onChange={(e) => { setPageSize(Number(e.target.value)); setOffset(0); }}
            className="px-2.5 py-2 rounded-lg bg-slate-900 border border-slate-800 text-xs text-white"
          >
            <option value={10}>10</option>
            <option value={25}>25</option>
            <option value={50}>50</option>
          </select>
        </label>
        <span className="text-slate-500" role="status">
          {totalUsers !== null ? `${totalUsers} total records` : `${users.length} records`}
        </span>
      </div>

      {loading ? <p role="status" className="text-xs text-slate-400">Loading staff accounts…</p> : (
        <div className="bg-slate-900 border border-slate-800 rounded-xl overflow-hidden">
          <table className="w-full text-left text-xs">
            <thead className="bg-slate-950/50 text-slate-400 border-b border-slate-800 uppercase font-semibold">
              <tr>
                <th className="px-5 py-3.5">Username</th>
                <th className="px-5 py-3.5">Email</th>
                <th className="px-5 py-3.5">Role</th>
                <th className="px-5 py-3.5">Status</th>
                <th className="px-5 py-3.5">Created At</th>
                <th className="px-5 py-3.5 text-right">Actions</th>
              </tr>
            </thead>
            <tbody className="divide-y divide-slate-800/60 text-slate-300">
              {users.length === 0 && (
                <tr>
                  <td colSpan={6} className="py-12 text-center text-slate-500">
                    {searchQuery || roleFilter || statusFilter !== 'ALL' ? 'No users match your search or filters.' : 'No users yet.'}
                  </td>
                </tr>
              )}
              {users.map((u) => {
                const editable = canManageUsers && canModifyTarget(u);
                return (
                  <tr key={u.id} className="hover:bg-slate-800/30">
                    <td className="px-5 py-4 font-bold text-white flex items-center gap-2">
                      <Shield className="w-4 h-4 text-emerald-400" />
                      {u.username}
                    </td>
                    <td className="px-5 py-4 text-slate-400">{u.email || '—'}</td>
                    <td className="px-5 py-4">
                      <span className="px-2 py-0.5 rounded text-[11px] font-mono font-bold bg-slate-800 text-emerald-400 border border-slate-700">
                        {(u.roles?.length ? u.roles : ['STAFF']).map(r => roleLabels[r] ?? r).join(', ')}
                      </span>
                    </td>
                    <td className="px-5 py-4">
                      <span
                        className={`px-2 py-0.5 rounded text-[11px] font-bold ${
                          u.isActive ? 'bg-emerald-500/10 text-emerald-400' : 'bg-rose-500/10 text-rose-400'
                        }`}
                      >
                        {u.isActive ? 'ACTIVE' : 'DEACTIVATED'}
                      </span>
                    </td>
                    <td className="px-5 py-4 text-slate-500">{new Date(u.createdAt).toLocaleDateString()}</td>
                    <td className="px-5 py-4 text-right space-x-2">
                      <button
                        type="button"
                        disabled={!editable || saving}
                        onClick={() => openEdit(u)}
                        className="inline-flex items-center gap-1 px-2.5 py-1 rounded bg-slate-800 hover:bg-slate-700 text-slate-300 text-xs font-semibold disabled:opacity-40"
                      >
                        <Pencil className="w-3 h-3" /> Edit
                      </button>
                      <button
                        type="button"
                        disabled={!editable || saving}
                        onClick={() => void handleToggleActive(u)}
                        className="px-3 py-1 rounded bg-slate-800 hover:bg-slate-700 text-slate-300 text-xs font-semibold disabled:opacity-40"
                      >
                        {u.isActive ? 'Deactivate' : 'Activate'}
                      </button>
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
      <nav className="flex items-center justify-between text-xs text-slate-400" aria-label="Staff pagination">
        <button
          type="button"
          onClick={() => setOffset(Math.max(0, offset - pageSize))}
          disabled={loading || offset === 0}
          className="flex items-center gap-1 px-3 py-1.5 rounded-lg bg-slate-900 border border-slate-800 disabled:opacity-40"
        >
          <ChevronLeft className="w-3.5 h-3.5" aria-hidden="true" /> Previous
        </button>
        <span>
          {totalUsers !== null
            ? `Page ${Math.floor(offset / pageSize) + 1} of ${Math.max(1, Math.ceil(totalUsers / pageSize))} · ${totalUsers} total (${users.length} shown)`
            : `Page ${Math.floor(offset / pageSize) + 1} (${users.length} shown)`}
        </span>
        <button
          type="button"
          onClick={() => setOffset(offset + pageSize)}
          disabled={loading || (totalUsers !== null ? offset + users.length >= totalUsers : users.length < pageSize)}
          className="flex items-center gap-1 px-3 py-1.5 rounded-lg bg-slate-900 border border-slate-800 disabled:opacity-40"
        >
          Next <ChevronRight className="w-3.5 h-3.5" aria-hidden="true" />
        </button>
      </nav>

      {/* Add User Modal */}
      {showAddModal && (
        <ModalFrame titleId="add-user-title" onClose={() => setShowAddModal(false)} className="bg-slate-900 border border-slate-800 rounded-2xl max-w-md p-6 space-y-4 shadow-2xl">
            <h3 id="add-user-title" className="text-base font-bold text-white">Create New Admin User</h3>
            {error && <div role="alert" className="p-3 bg-rose-500/10 text-rose-400 text-xs rounded">{error}</div>}
            <form onSubmit={handleCreateUser} className="space-y-4 text-xs">
              <div>
                <label htmlFor="add-user-title-field-1" className="block text-slate-400 mb-1">Username</label>
                <input
                  id="add-user-title-field-1"
                  aria-label="New username"
                  type="text"
                  required
                  value={newUsername}
                  onChange={(e) => setNewUsername(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                />
              </div>
              <div>
                <label htmlFor="add-user-title-field-2" className="block text-slate-400 mb-1">Email</label>
                <input
                  id="add-user-title-field-2"
                  aria-label="New email"
                  type="email"
                  value={newEmail}
                  onChange={(e) => setNewEmail(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                />
              </div>
              <div>
                <label htmlFor="add-user-title-field-3" className="block text-slate-400 mb-1">Password</label>
                <input
                  id="add-user-title-field-3"
                  aria-label="New password"
                  type="password"
                  required
                  value={newPassword}
                  onChange={(e) => setNewPassword(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                />
              </div>
              <div>
                <label htmlFor="add-user-title-field-4" className="block text-slate-400 mb-1">Role</label>
                <select
                  id="add-user-title-field-4"
                  aria-label="New user role"
                  value={newRole}
                  onChange={(e) => setNewRole(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                >
                  {isSuperAdmin && <option value="SUPER_ADMIN">SUPER_ADMIN (Owner)</option>}
                  {isSuperAdmin && <option value="ADMIN">ADMIN (Manager)</option>}
                  <option value="STAFF">STAFF (Cashier)</option>
                </select>
              </div>
              {isSuperAdmin && branches.length > 0 && (
                <div>
                  <label htmlFor="add-user-title-field-5" className="block text-slate-400 mb-1">Branch assignment</label>
                  <select id="add-user-title-field-5" aria-label="New user branch" value={newBranchId} onChange={e => setNewBranchId(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white">
                    <option value="">Default / unscoped</option>
                    {branches.map(branch => <option key={branch.id} value={branch.id}>{branch.name} ({branch.code})</option>)}
                  </select>
                </div>
              )}
              <div className="flex justify-end gap-3 pt-2">
                <button
                  type="button"
                  disabled={saving}
                  onClick={() => setShowAddModal(false)}
                  className="px-4 py-2 rounded bg-slate-800 text-slate-300"
                >
                  Cancel
                </button>
                <button type="submit" disabled={saving} className="px-4 py-2 rounded bg-emerald-600 text-white font-semibold">
                  {saving ? 'Creating…' : 'Create Account'}
                </button>
              </div>
            </form>
        </ModalFrame>
      )}

      {/* Edit User Modal */}
      {editing && (
        <ModalFrame titleId="edit-user-title" onClose={() => setEditing(null)} className="bg-slate-900 border border-slate-800 rounded-2xl max-w-md p-6 space-y-4 shadow-2xl">
            <h3 id="edit-user-title" className="text-base font-bold text-white">Edit Staff Account: {editing.username}</h3>
            {editError && <div role="alert" className="p-3 bg-rose-500/10 text-rose-400 text-xs rounded">{editError}</div>}
            <form onSubmit={handleUpdateUser} className="space-y-4 text-xs">
              <div>
                <label htmlFor="edit-user-title-field-1" className="block text-slate-400 mb-1">Email</label>
                <input
                  id="edit-user-title-field-1" aria-label="Edit email"
                  type="email"
                  value={editEmail}
                  onChange={(e) => setEditEmail(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                />
              </div>
              <div>
                <label htmlFor="edit-user-title-field-2" className="block text-slate-400 mb-1">Assigned Role</label>
                <select
                  id="edit-user-title-field-2" aria-label="Edit user role"
                  value={editRole}
                  onChange={(e) => setEditRole(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                >
                  {isSuperAdmin && <option value="SUPER_ADMIN">SUPER_ADMIN (Owner)</option>}
                  {isSuperAdmin && <option value="ADMIN">ADMIN (Manager)</option>}
                  <option value="STAFF">STAFF (Cashier)</option>
                </select>
              </div>
              {isSuperAdmin && branches.length > 0 && (
                <div>
                  <label htmlFor="edit-user-title-field-3" className="block text-slate-400 mb-1">Branch assignment</label>
                  <select id="edit-user-title-field-3" aria-label="Edit user branch" value={editBranchId} onChange={e => setEditBranchId(e.target.value)} className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white">
                    <option value="">Default / unscoped</option>
                    {branches.map(branch => <option key={branch.id} value={branch.id}>{branch.name} ({branch.code})</option>)}
                  </select>
                </div>
              )}
              <label className="flex items-center gap-2 text-slate-300">
                <input type="checkbox" checked={editActive} onChange={(e) => setEditActive(e.target.checked)} />
                Account active
              </label>
              <div className="flex justify-end gap-3 pt-2">
                <button
                  type="button"
                  disabled={saving}
                  onClick={() => setEditing(null)}
                  className="px-4 py-2 rounded bg-slate-800 text-slate-300"
                >
                  Cancel
                </button>
                <button type="submit" disabled={saving} className="px-4 py-2 rounded bg-emerald-600 text-white font-semibold">
                  {saving ? 'Saving…' : 'Save Changes'}
                </button>
              </div>
            </form>
        </ModalFrame>
      )}
    </div>
  );
};
