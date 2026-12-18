import { t } from '../lib/i18n';
import { useState } from 'react';
import { ArrowRight, CheckCircle2, Cloud, HardDrive, ShieldCheck } from 'lucide-react';
import type { StorageConfig } from '@dunckops/contracts';
import { Button } from './ui/Button';
import { Card, CardContent, CardHeader, CardTitle } from './ui/Card';
import { Select } from './ui/Select';

interface StorageReplicationGuideProps {
  configs: StorageConfig[];
  isActivating: boolean;
  onAddPrimary: () => void;
  onAddSecondary: () => void;
  onActivate: (primaryId: string, secondaryId: string) => void;
}

export function StorageReplicationGuide({
  configs,
  isActivating,
  onAddPrimary,
  onAddSecondary,
  onActivate,
}: StorageReplicationGuideProps) {
  const existingPair = configs.find((config) => config.replicationStorageConfigId);
  const [primaryId, setPrimaryId] = useState('');
  const [secondaryId, setSecondaryId] = useState('');

  const resolvedPrimaryId = configs.some((config) => config.id === primaryId)
    ? primaryId
    : existingPair?.id || configs[0]?.id || '';
  const resolvedSecondaryId = configs.some(
    (config) => config.id === secondaryId && config.id !== resolvedPrimaryId,
  )
    ? secondaryId
    : existingPair?.replicationStorageConfigId || configs.find((config) => config.id !== resolvedPrimaryId)?.id || '';
  const primary = configs.find((config) => config.id === resolvedPrimaryId);
  const secondary = configs.find((config) => config.id === resolvedSecondaryId);

  return (
    <Card className="border-primary-500/30 bg-gradient-to-br from-primary-500/10 via-slate-950 to-sky-500/10">
      <CardHeader>
        <div className="flex flex-col gap-3 sm:flex-row sm:items-start sm:justify-between">
          <div>
            <p className="text-xs font-semibold uppercase tracking-[0.2em] text-primary-300">{t("Proteção em dois destinos")}</p>
            <CardTitle className="mt-1 flex items-center gap-2">
              <ShieldCheck className="h-5 w-5 text-primary-300" />{t("Backup local com cópia externa")}</CardTitle>
          </div>
          {existingPair && (
            <span className="inline-flex w-fit items-center gap-1.5 rounded-full border border-emerald-400/30 bg-emerald-500/10 px-3 py-1 text-xs font-semibold text-emerald-200">
              <CheckCircle2 className="h-3.5 w-3.5" />{t("Réplica configurada")}</span>
          )}
        </div>
      </CardHeader>
      <CardContent className="space-y-5">
        <p className="max-w-3xl text-sm leading-relaxed text-slate-300">{t("Use o disco local da VPS (ou o seu próprio MinIO) como destino primário para restores rápidos e um storage externo, como Cloudflare R2, como cópia de segurança fora da VPS.")}</p>

        <div className="grid gap-3 lg:grid-cols-3">
          <div className="rounded-xl border border-white/10 bg-black/20 p-4">
            <div className="mb-3 flex items-center gap-2 text-primary-200">
              <HardDrive className="h-4 w-4" />
              <span className="text-xs font-semibold uppercase tracking-wide">{t("1. Primário")}</span>
            </div>
            <p className="text-sm font-medium text-slate-100">{t("Disco local da VPS")}</p>
            <p className="mt-1 text-xs leading-relaxed text-slate-400">{t("Recebe os backups e logs de transação primeiro. É a origem preferida nos restores.")}</p>
            <Button type="button" variant="secondary" size="sm" className="mt-3" onClick={onAddPrimary}>{t("Adicionar disco local")}</Button>
          </div>

          <div className="rounded-xl border border-white/10 bg-black/20 p-4">
            <div className="mb-3 flex items-center gap-2 text-sky-200">
              <Cloud className="h-4 w-4" />
              <span className="text-xs font-semibold uppercase tracking-wide">{t("2. Secundário")}</span>
            </div>
            <p className="text-sm font-medium text-slate-100">{t("Cloudflare R2 ou S3")}</p>
            <p className="mt-1 text-xs leading-relaxed text-slate-400">{t("Recebe a cópia em background e protege contra perda da VPS ou do disco local.")}</p>
            <Button type="button" variant="secondary" size="sm" className="mt-3" onClick={onAddSecondary}>{t("Adicionar storage externo")}</Button>
          </div>

          <div className="rounded-xl border border-primary-400/25 bg-primary-500/5 p-4">
            <div className="mb-3 flex items-center gap-2 text-primary-200">
              <ShieldCheck className="h-4 w-4" />
              <span className="text-xs font-semibold uppercase tracking-wide">{t("3. Ativar réplica")}</span>
            </div>
            <p className="text-xs leading-relaxed text-slate-400">{t("O DunckOps testa os dois destinos antes de salvar o vínculo.")}</p>
            <div className="mt-3 space-y-2">
              <Select
                aria-label={t("Storage primário")}
                value={resolvedPrimaryId}
                onChange={(event) => setPrimaryId(event.target.value)}
                options={[
                  { value: '', label: t("Selecione o primário") },
                  ...configs.map((config) => ({ value: config.id, label: config.name })),
                ]}
              />
              <Select
                aria-label={t("Storage secundário")}
                value={resolvedSecondaryId}
                onChange={(event) => setSecondaryId(event.target.value)}
                options={[
                  { value: '', label: t("Selecione a réplica") },
                  ...configs
                    .filter((config) => config.id !== resolvedPrimaryId)
                    .map((config) => ({ value: config.id, label: config.name })),
                ]}
              />
              <Button
                type="button"
                size="sm"
                className="w-full"
                disabled={!primary || !secondary}
                isLoading={isActivating}
                onClick={() => onActivate(resolvedPrimaryId, resolvedSecondaryId)}
              >{t("Testar e ativar réplica")}</Button>
            </div>
          </div>
        </div>

        {primary && secondary && (
          <div className="flex flex-wrap items-center gap-2 rounded-xl border border-primary-400/20 bg-primary-500/5 px-4 py-3 text-sm text-primary-100">
            <HardDrive className="h-4 w-4" />
            <span className="font-semibold">{primary.name}</span>
            <ArrowRight className="h-4 w-4 text-primary-300" />
            <Cloud className="h-4 w-4" />
            <span className="font-semibold">{secondary.name}</span>
          </div>
        )}

        <div className="grid gap-3 text-xs leading-relaxed md:grid-cols-3">
          <div className="rounded-lg border border-white/10 bg-black/20 p-3 text-slate-400">
            <span className="block font-semibold text-slate-200">{t("Operação normal")}</span>{t("O backup grava no primário e a cópia para o secundário ocorre de forma assíncrona. Não há balanceamento entre os dois destinos.")}</div>
          <div className="rounded-lg border border-white/10 bg-black/20 p-3 text-slate-400">
            <span className="block font-semibold text-slate-200">{t("Falha do banco")}</span>{t("Ao iniciar um restore, os dados são buscados primeiro no primário. O banco de origem não precisa estar disponível para restaurar um backup válido.")}</div>
          <div className="rounded-lg border border-amber-400/25 bg-amber-500/5 p-3 text-amber-100/80">
            <span className="block font-semibold text-amber-100">{t("Falha do primário")}</span>{t("Se a tentativa no primário falhar, o DunckOps valida a réplica e tenta o restore nela. Se a cópia ainda não existir ou não for íntegra, o job falha com o motivo registrado.")}</div>
        </div>
      </CardContent>
    </Card>
  );
}
