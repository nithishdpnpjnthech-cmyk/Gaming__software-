import { apiClient } from './api';

export interface UserNotificationItem {
  id: string;
  recipientUserId: string;
  sourceOutboxId?: string | null;
  title: string;
  message: string;
  notificationType: string;
  entityType?: string | null;
  entityId?: string | null;
  status: 'UNREAD' | 'READ' | string;
  isRead: boolean;
  createdAtUtc: string;
  readAtUtc?: string | null;
}

export interface UserNotificationPage {
  unreadCount: number;
  totalCount: number;
  offset: number;
  limit: number;
  items: UserNotificationItem[];
}

export async function listMyNotifications(
  params?: { offset?: number; limit?: number; status?: string; type?: string },
  signal?: AbortSignal,
): Promise<UserNotificationPage> {
  const res = await apiClient.get<UserNotificationPage>('/notifications', { params, signal });
  const data = res?.data;
  if (!data || !Array.isArray(data.items)) {
    return { unreadCount: 0, totalCount: 0, offset: params?.offset ?? 0, limit: params?.limit ?? 50, items: [] };
  }
  return data;
}

export async function getUnreadNotificationCount(signal?: AbortSignal): Promise<number> {
  const res = await apiClient.get<{ unreadCount?: number }>('/notifications/unread-count', { signal });
  return typeof res?.data?.unreadCount === 'number' ? res.data.unreadCount : 0;
}

export async function markNotificationRead(id: string): Promise<UserNotificationItem> {
  const res = await apiClient.post<UserNotificationItem>(`/notifications/${id}/read`, {});
  return res.data;
}

export async function markAllNotificationsRead(): Promise<{ updatedCount: number }> {
  const res = await apiClient.post<{ updatedCount: number }>('/notifications/read-all', {});
  return res?.data ?? { updatedCount: 0 };
}

