import React, { useEffect, useState } from 'react';
import { apiClient } from '../services/api';
import { readApiError } from '../services/api-error';
import { useAuth } from '../contexts/AuthContext';
import { User } from '../types';
import { UserPlus, Shield, Pencil } from 'lucide-react';
import { ListPager, ListToolbar, useList } from '../components/ListControls';

const roleLabels: Record<string, string> = {
  SUPER_ADMIN: 'SUPER_ADMIN (Owner)',
  ADMIN: 'ADMIN (Manager)',
  STAFF: 'STAFF (Cashier)',
};

const emailPattern = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

export const UsersPage: React.FC = () => {
  const { user: currentUser } = useAuth();
  const isSuperAdmin = currentUser?.roles?.includes('SUPER_ADMIN') ?? false;
  const canManageUsers = isSuperAdmin || (currentUser?.roles?.includes('ADMIN') ?? false);
  const [users, setUsers] = useState<User[]>([]);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [loadError, setLoadError] = useState('');
  const [feedback, setFeedback] = useState('');
  const list = useList(users, {
    text: u => [u.username, u.email, ...(u.roles ?? [])],
    filters: [
      { label: 'Role', get: u => u.roles?.join(', ') || 'STAFF' },
      { label: 'Status', get: u => (u.isActive ? 'ACTIVE' : 'DEACTIVATED') },
    ],
  });
  const [showAddModal, setShowAddModal] = useState(false);
  const [newUsername, setNewUsername] = useState('');
  const [newEmail, setNewEmail] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [newRole, setNewRole] = useState('STAFF');
  const [error, setError] = useState('');
  const [editing, setEditing] = useState<User | null>(null);
  const [editEmail, setEditEmail] = useState('');
  const [editRole, setEditRole] = useState('STAFF');
  const [editActive, setEditActive] = useState(true);
  const [editError, setEditError] = useState('');

  const fetchUsers = async () => {
    setLoading(true);
    setLoadError('');
    try {
      const res = await apiClient.get<User[]>('/users');
      setUsers(res.data);
    } catch (err) {
      setLoadError(readApiError(err).message || 'Could not load staff users.');
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void fetchUsers();
  }, []);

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

      <ListToolbar list={list} placeholder="Search username, email or role" />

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
              {list.rows.length === 0 && (
                <tr>
                  <td colSpan={6} className="py-12 text-center text-slate-500">
                    {users.length ? 'No users match your search or filters.' : 'No users yet.'}
                  </td>
                </tr>
              )}
              {list.rows.map((u) => {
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
      <ListPager list={list} />

      {/* Add User Modal */}
      {showAddModal && (
        <div className="fixed inset-0 bg-slate-950/80 backdrop-blur-sm z-50 flex items-center justify-center p-4">
          <div className="bg-slate-900 border border-slate-800 rounded-2xl max-w-md w-full p-6 space-y-4 shadow-2xl">
            <h3 className="text-base font-bold text-white">Create Staff / Admin User</h3>
            {error && <div role="alert" className="p-3 bg-rose-500/10 text-rose-400 text-xs rounded">{error}</div>}
            <form onSubmit={handleCreateUser} className="space-y-4 text-xs">
              <div>
                <label className="block text-slate-400 mb-1">Username</label>
                <input
                  aria-label="New username"
                  type="text"
                  required
                  value={newUsername}
                  onChange={(e) => setNewUsername(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                />
              </div>
              <div>
                <label className="block text-slate-400 mb-1">Email</label>
                <input
                  aria-label="New email"
                  type="email"
                  value={newEmail}
                  onChange={(e) => setNewEmail(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                />
              </div>
              <div>
                <label className="block text-slate-400 mb-1">Password</label>
                <input
                  aria-label="New password"
                  type="password"
                  required
                  value={newPassword}
                  onChange={(e) => setNewPassword(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                />
              </div>
              <div>
                <label className="block text-slate-400 mb-1">Role</label>
                <select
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
          </div>
        </div>
      )}

      {/* Edit User Modal */}
      {editing && (
        <div className="fixed inset-0 bg-slate-950/80 backdrop-blur-sm z-50 flex items-center justify-center p-4">
          <div className="bg-slate-900 border border-slate-800 rounded-2xl max-w-md w-full p-6 space-y-4 shadow-2xl">
            <h3 className="text-base font-bold text-white">Edit Staff Account: {editing.username}</h3>
            {editError && <div role="alert" className="p-3 bg-rose-500/10 text-rose-400 text-xs rounded">{editError}</div>}
            <form onSubmit={handleUpdateUser} className="space-y-4 text-xs">
              <div>
                <label className="block text-slate-400 mb-1">Email</label>
                <input
                  aria-label="Edit email"
                  type="email"
                  value={editEmail}
                  onChange={(e) => setEditEmail(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                />
              </div>
              <div>
                <label className="block text-slate-400 mb-1">Assigned Role</label>
                <select
                  aria-label="Edit user role"
                  value={editRole}
                  onChange={(e) => setEditRole(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                >
                  {isSuperAdmin && <option value="SUPER_ADMIN">SUPER_ADMIN (Owner)</option>}
                  {isSuperAdmin && <option value="ADMIN">ADMIN (Manager)</option>}
                  <option value="STAFF">STAFF (Cashier)</option>
                </select>
              </div>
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
          </div>
        </div>
      )}
    </div>
  );
};
