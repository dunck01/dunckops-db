import { t } from '../lib/i18n';

// DunckOps first so it stays visible when the table scrolls sideways on phones.
const columns = ['DunckOps', 'Dump agendado', 'Snapshot da VPS'];
const rows: [string, string, string, string][] = [
  ['Voltar para um minuto exato (PITR)', 'Sim, em PostgreSQL, MySQL, MariaDB, MongoDB e Cassandra', 'Não, só até o último dump', 'Não'],
  ['Perda máxima de dados', 'Até o último log arquivado (WAL, binlog, oplog ou commitlog)', 'Tudo desde o último dump', 'Tudo desde o último snapshot'],
  ['Prova de que o restore funciona', 'Restore automático em ambiente isolado, com dados conferidos', 'Manual, se alguém lembrar', 'Não'],
  ['Depois do restore', 'Banco novo, isolado e já protegido', 'Você cria e configura o banco', 'A VPS inteira volta no tempo'],
  ['Lacunas e RPO', 'Detectados e mostrados no painel, com alerta', 'Não se aplica', 'Não'],
  ['Bancos em nuvem (RDS, Cloud SQL, Atlas)', 'Dump lógico com prova de restore semanal', 'Dump lógico', 'Não se aplica'],
  ['Recuperar só um banco', 'Sim', 'Sim', 'Não, volta a VPS inteira'],
];

export function ComparisonSection() {
  return (
    <section id="comparativo" className="scroll-mt-24 py-20 sm:py-24">
      <div className="mx-auto max-w-5xl px-4 sm:px-6 lg:px-8">
        <p className="landing-label">{t('Comparativo')}</p>
        <h2 className="mt-3 text-3xl font-bold tracking-[-0.03em] text-white sm:text-4xl">{t('Dump agendado não é recuperação comprovada')}</h2>
        <div className="editorial-case mt-10 overflow-x-auto">
          <table className="w-full min-w-[640px] text-left text-sm">
            <thead>
              <tr className="border-b border-white/10">
                <th className="p-4 font-medium text-slate-500">{t('Banco em VPS')}</th>
                {columns.map((name, index) => <th key={name} scope="col" className={`p-4 font-semibold ${index === 0 ? 'text-primary-300' : 'text-slate-300'}`}>{t(name)}</th>)}
              </tr>
            </thead>
            <tbody>
              {rows.map(([label, ...cells]) => (
                <tr key={label} className="border-b border-white/5 last:border-0">
                  <th scope="row" className="p-4 font-medium text-slate-200">{t(label)}</th>
                  {cells.map((cell, index) => <td key={index} className={`p-4 ${index === 0 ? 'text-slate-100' : 'text-slate-400'}`}>{t(cell)}</td>)}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>
    </section>
  );
}
