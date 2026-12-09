import React, { useEffect, useState } from 'react';
import { ModalFrame } from '../components/ModalFrame';
import { readApiError } from '../services/api-error';
import { apiClient } from '../services/api';
import { User } from '../types';
import { UserPlus, Shield } from 'lucide-react';
import { ListPager, ListToolbar, useList } from '../components/ListControls';

export const UsersPage: React.FC = () => {
  const [users, setUsers] = useState<User[]>([]);
  const [loadError, setLoadError] = useState('');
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

  const fetchUsers = async () => {
    try {
      const res = await apiClient.get<User[]>('/users');
      setLoadError('');
      setUsers(res.data);
    } catch (err) {
      setLoadError(`Users could not be loaded. ${readApiError(err).message.replace(/\.$/, "")}.`);
    }
  };

  useEffect(() => {
    fetchUsers();
  }, []);

  const handleCreateUser = async (e: React.FormEvent) => {
    e.preventDefault();
    setError('');

    try {
      await apiClient.post('/users', {
        username: newUsername,
        email: newEmail,
        password: newPassword,
        roles: [newRole],
      });
      setShowAddModal(false);
      setNewUsername('');
      setNewEmail('');
      setNewPassword('');
      fetchUsers();
    } catch (err: any) {
      setError(err.response?.data?.message || 'Failed to create user');
    }
  };

  const handleToggleActive = async (id: string, currentActive: boolean) => {
    try {
      await apiClient.put(`/users/${id}/status`, !currentActive);
      fetchUsers();
    } catch (err) {
      setLoadError(`The user's status was not changed. ${readApiError(err).message.replace(/\.$/, "")}.`);
    }
  };

  return (
    <div className="space-y-6">
      {loadError && (
        <div role="alert" className="rounded-xl border border-red-500/40 bg-red-500/10 px-4 py-3 text-sm text-red-200">
          {loadError}
        </div>
      )}
      <div className="flex items-center justify-between">
        <div>
          <h1 className="text-2xl font-bold text-white tracking-tight">Staff &amp; Admin User Management</h1>
          <p className="text-sm text-slate-400 mt-1">
            Manage administrative accounts, role assignments, and authentication permissions.
          </p>
        </div>
        <button
          onClick={() => setShowAddModal(true)}
          className="flex items-center gap-2 px-4 py-2.5 rounded-lg bg-emerald-600 hover:bg-emerald-500 text-white text-xs font-semibold shadow-lg shadow-emerald-950/40"
        >
          <UserPlus className="w-4 h-4" />
          Add Administrator
        </button>
      </div>

      <ListToolbar list={list} placeholder="Search username, email or role" />

      <div className="bg-slate-900 border border-slate-800 rounded-xl overflow-x-auto">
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
            {list.rows.map((u) => (
              <tr key={u.id} className="hover:bg-slate-800/30">
                <td className="px-5 py-4 font-bold text-white flex items-center gap-2">
                  <Shield className="w-4 h-4 text-emerald-400" />
                  {u.username}
                </td>
                <td className="px-5 py-4 text-slate-400">{u.email || '—'}</td>
                <td className="px-5 py-4">
                  <span className="px-2 py-0.5 rounded text-[11px] font-mono font-bold bg-slate-800 text-emerald-400 border border-slate-700">
                    {u.roles?.join(', ') || 'STAFF'}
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
                <td className="px-5 py-4 text-right">
                  <button
                    onClick={() => handleToggleActive(u.id, u.isActive)}
                    className="px-3 py-1 rounded bg-slate-800 hover:bg-slate-700 text-slate-300 text-xs font-semibold"
                  >
                    {u.isActive ? 'Deactivate' : 'Activate'}
                  </button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <ListPager list={list} />

      {/* Add User Modal */}
      {showAddModal && (
        <ModalFrame titleId="add-user-title" onClose={() => setShowAddModal(false)} className="bg-slate-900 border border-slate-800 rounded-2xl max-w-md w-full p-6 space-y-4 shadow-2xl">
            <h3 className="text-base font-bold text-white" id="add-user-title">Create New Admin User</h3>
            {error && <div role="alert" className="p-3 bg-rose-500/10 text-rose-400 text-xs rounded">{error}</div>}
            <form onSubmit={handleCreateUser} className="space-y-4 text-xs">
              <div>
                <label className="block text-slate-400 mb-1" htmlFor="add-user-title-field-1">Username</label>
                <input id="add-user-title-field-1"
                  type="text"
                  required
                  value={newUsername}
                  onChange={(e) => setNewUsername(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                />
              </div>
              <div>
                <label className="block text-slate-400 mb-1" htmlFor="add-user-title-field-2">Email</label>
                <input id="add-user-title-field-2"
                  type="email"
                  value={newEmail}
                  onChange={(e) => setNewEmail(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                />
              </div>
              <div>
                <label className="block text-slate-400 mb-1" htmlFor="add-user-title-field-3">Password</label>
                <input id="add-user-title-field-3"
                  type="password"
                  required
                  value={newPassword}
                  onChange={(e) => setNewPassword(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                />
              </div>
              <div>
                <label className="block text-slate-400 mb-1" htmlFor="add-user-title-field-4">Role</label>
                <select id="add-user-title-field-4"
                  value={newRole}
                  onChange={(e) => setNewRole(e.target.value)}
                  className="w-full px-3 py-2 bg-slate-950 border border-slate-700 rounded text-white"
                >
                  <option value="SUPER_ADMIN">SUPER_ADMIN (Full System Access)</option>
                  <option value="ADMIN">ADMIN (Operations &amp; Devices)</option>
                  <option value="STAFF">STAFF (Read-only monitoring)</option>
                </select>
              </div>
              <div className="flex justify-end gap-3 pt-2">
                <button
                  type="button"
                  onClick={() => setShowAddModal(false)}
                  className="px-4 py-2 rounded bg-slate-800 text-slate-300"
                >
                  Cancel
                </button>
                <button type="submit" className="px-4 py-2 rounded bg-emerald-600 text-white font-semibold">
                  Create Account
                </button>
              </div>
            </form>
        </ModalFrame>
      )}
    </div>
  );
};
