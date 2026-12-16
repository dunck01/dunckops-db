import { t } from '../lib/i18n';
import { CartesianGrid, LineChart, Line, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import { Card, CardContent, CardHeader, CardTitle } from './ui/Card';
import { Tooltip as InfoTooltip } from './ui/Tooltip';

export function MetricChart({ title, description, data, dataKey, color }: { title: string; description?: string; data: Array<Record<string, string | number>>; dataKey: string; color: string }) {
  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center">
          {title}
          {description && <InfoTooltip content={description} />}
        </CardTitle>
      </CardHeader>
      <CardContent className="h-56">
        {!data.length ? (
          <p className="text-sm text-slate-500">{t("Sem métricas ainda.")}</p>
        ) : (
          <ResponsiveContainer width="100%" height="100%">
            <LineChart data={data}>
              <CartesianGrid stroke="rgba(148,163,184,0.14)" vertical={false} />
              <XAxis dataKey="time" stroke="#94a3b8" tick={{ fontSize: 11 }} />
              <YAxis stroke="#94a3b8" tick={{ fontSize: 11 }} />
              <Tooltip contentStyle={{ background: '#0f172a', border: '1px solid rgba(148,163,184,0.22)', borderRadius: 12, color: '#e2e8f0' }} />
              <Line type="monotone" dataKey={dataKey} stroke={color} strokeWidth={2} dot={false} />
            </LineChart>
          </ResponsiveContainer>
        )}
      </CardContent>
    </Card>
  );
}
