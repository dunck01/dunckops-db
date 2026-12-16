import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { api } from '../lib/api';

export interface Project {
  id: string;
  name: string;
  slug: string;
  description: string | null;
  environment: 'production' | 'staging' | 'development';
  status: string;
  createdAt: string;
  updatedAt: string;
  _count?: { databases: number; storageConfigs: number };
}

import type { PagedResult } from '@dunckops/contracts';

export function useProjects(page = 1, pageSize = 10, search = '') {
  return useQuery({
    queryKey: ['projects', page, pageSize, search],
    queryFn: async () => {
      const response = await api.get<PagedResult<Project>>('/projects', {
        params: { page, pageSize, search: search || undefined }
      });
      return response.data;
    },
  });
}

export function useProject(id: string | undefined) {
  return useQuery({
    queryKey: ['project', id],
    queryFn: async () => {
      const res = await api.get(`/projects/${id}`);
      return res.data.project as Project;
    },
    enabled: !!id,
  });
}

export function useCreateProject() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (data: { name: string; slug: string; description?: string; environment?: string }) => {
      const res = await api.post('/projects', data);
      return res.data.project as Project;
    },
    onSuccess: () => {
      qc.invalidateQueries({ queryKey: ['projects'] });
    },
  });
}

export function useDeleteProject() {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: async (projectId: string) => {
      await api.delete(`/projects/${projectId}`);
    },
    onSuccess: (_data, projectId) => {
      qc.invalidateQueries({ queryKey: ['projects'] });
      qc.removeQueries({ queryKey: ['project', projectId] });
    },
  });
}
