import React from 'react';
import { Routes, Route, Navigate } from 'react-router-dom';
import { useAuth } from '../contexts/AuthContext';
import { DashboardLayout } from '../layouts/DashboardLayout';
import { LoginPage } from '../pages/LoginPage';
import { DashboardPage } from '../pages/DashboardPage';
import { DevicesPage } from '../pages/DevicesPage';
import { PendingApprovalsPage } from '../pages/PendingApprovalsPage';
import { CommandsPage } from '../pages/CommandsPage';
import { UsersPage } from '../pages/UsersPage';
import { RolesPage } from '../pages/RolesPage';
import { AuditLogsPage } from '../pages/AuditLogsPage';
import { SecurityEventsPage } from '../pages/SecurityEventsPage';
import { SettingsPage } from '../pages/SettingsPage';
import { SessionsPage } from '../pages/SessionsPage';
import { BillingPage } from '../pages/BillingPage';
import { CustomerPage } from '../pages/customerPage';
import { SecurityPoliciesPage } from '../pages/SecurityPoliciesPage';
import { ReportsPage } from '../pages/ReportsPage';
import { NotificationsPage } from '../pages/NotificationsPage';

const ProtectedRoute: React.FC<{ children: React.ReactElement }> = ({ children }) => {
  const { token, isLoading } = useAuth();

  if (isLoading) {
    return (
      <div className="min-h-screen bg-slate-950 flex items-center justify-center text-emerald-400">
        Loading...
      </div>
    );
  }

  if (!token) {
    return <Navigate to="/login" replace />;
  }

  return children;
};

export const AppRoutes: React.FC = () => {
  return (
    <Routes>
      <Route path="/login" element={<LoginPage />} />

      <Route
        path="/"
        element={
          <ProtectedRoute>
            <DashboardLayout />
          </ProtectedRoute>
        }
      >
        <Route index element={<DashboardPage />} />
        <Route path="sessions" element={<SessionsPage />} />
        <Route path="billing" element={<BillingPage />} />
        <Route path="customers" element={<CustomerPage />} />
        <Route path="devices" element={<DevicesPage />} />
        <Route path="approvals" element={<PendingApprovalsPage />} />
        <Route path="commands" element={<CommandsPage />} />
        <Route path="users" element={<UsersPage />} />
        <Route path="roles" element={<RolesPage />} />
        <Route path="audit-logs" element={<AuditLogsPage />} />
        <Route path="security-policies" element={<SecurityPoliciesPage />} />
        <Route path="security-events" element={<SecurityEventsPage />} />
        <Route path="reports" element={<ReportsPage />} />
        <Route path="notifications" element={<NotificationsPage />} />
        <Route path="settings" element={<SettingsPage />} />
      </Route>

      <Route path="*" element={<Navigate to="/" replace />} />
    </Routes>
  );
};
