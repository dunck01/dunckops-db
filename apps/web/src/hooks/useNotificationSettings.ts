import type { EmailChannel, WebhookChannel } from '../components/ExtraNotificationChannels';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';

export interface NotificationSettings {
  companyId: string;
  telegramEnabled: boolean;
  telegramBotToken?: string;
  telegramChatId?: string;
  slackEnabled: boolean;
  slackWebhookUrl?: string;
  teamsEnabled: boolean;
  teamsWebhookUrl?: string;
  discordEnabled: boolean;
  discordWebhookUrl?: string;
  email?: EmailChannel | null;
  mattermost?: WebhookChannel | null;
  webhook?: WebhookChannel | null;
}

export function useNotificationSettings() {
  return useQuery({
    queryKey: ['notification-settings'],
    queryFn: async () => {
      const res = await api.get('/notification-settings');
      return res.data as NotificationSettings;
    },
  });
}

export function useUpdateNotificationSettings() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (data: Omit<NotificationSettings, 'companyId'>) => {
      const res = await api.put('/notification-settings', data);
      return res.data;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['notification-settings'] });
    },
  });
}

export function useTestNotificationSettings() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async ({ channel, ...data }: { channel: string } & Omit<NotificationSettings, 'companyId'>) => {
      const res = await api.post(`/notification-settings/test/${channel}`, data);
      return res.data;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['notification-logs'] });
    }
  });
}

export interface NotificationLog {
  id: string;
  alertId?: string;
  alertMessage?: string;
  alertType?: string;
  channel: string;
  recipient: string;
  status: string;
  errorMessage?: string;
  sentAt: string;
}

export interface NotificationLogsResponse {
  items: NotificationLog[];
  totalCount: number;
  page: number;
  pageSize: number;
}

export function useNotificationLogs(page = 1, pageSize = 10, channel = '', status = '') {
  return useQuery({
    queryKey: ['notification-logs', page, pageSize, channel, status],
    queryFn: async () => {
      const res = await api.get('/notification-settings/logs', {
        params: { page, pageSize, channel, status },
      });
      return res.data as NotificationLogsResponse;
    },
    refetchInterval: 15000,
  });
}
