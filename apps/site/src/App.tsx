import { lazy, Suspense } from 'react';
import { localizedUrl, routePath, t } from './lib/i18n';
import { Navbar } from './components/Navbar';
import { HeroSection } from './components/HeroSection';
import { MultiEngineShowcase } from './components/MultiEngineShowcase';
import { HowItWorksSection } from './components/HowItWorksSection';
import { FeaturesSection } from './components/FeaturesSection';
import { DelayedStandbySection } from './components/DelayedStandbySection';
import { ComparisonSection } from './components/ComparisonSection';
import { ProofSections } from './components/ProofSections';
import { HomeInstallSection } from './components/HomeInstallSection';
import { OpenSourceSection } from './components/OpenSourceSection';
import { CTASection } from './components/CTASection';
import { Footer } from './components/Footer';
import { FAQSection } from './components/FAQSection';

const LegalPage = lazy(() => import('./components/LegalPage').then((m) => ({ default: m.LegalPage })));
const GettingStartedPage = lazy(() => import('./components/GettingStartedPage').then((m) => ({ default: m.GettingStartedPage })));

function PageFallback() {
  return <div className="min-h-screen bg-zinc-950" />;
}

function NotFound() {
  return (
    <main className="mx-auto flex min-h-[70vh] max-w-2xl flex-col items-center justify-center px-4 pt-28 text-center">
      <p className="text-xs font-semibold uppercase tracking-[0.24em] text-primary-400">404</p>
      <h1 className="mt-3 text-3xl font-bold text-slate-50 sm:text-4xl">{t('Página não encontrada')}</h1>
      <p className="mt-4 text-sm leading-relaxed text-slate-400">{t('O endereço acessado não existe neste site.')}</p>
      <a
        href={localizedUrl('/')}
        className="mt-8 inline-flex items-center rounded-lg border border-primary-500/50 bg-primary-600 px-5 py-3 text-sm font-semibold text-white transition-colors hover:bg-primary-500"
      >
        {t('Voltar para a página inicial')}
      </a>
    </main>
  );
}

export function App() {
  const path = routePath();
  const legalPage = path === '/termos' || path === '/terms' ? 'terms' : path === '/privacidade' || path === '/privacy' ? 'privacy' : null;
  const isHome = path === '/';

  return (
    <div className={`site-shell min-h-screen relative overflow-hidden ${isHome ? 'landing-page' : 'bg-zinc-950'}`}>
      {isHome && <div className="editorial-rule absolute top-0 inset-x-0 pointer-events-none" />}
      <div className="relative z-10">
        <Navbar />
        <Suspense fallback={<PageFallback />}>
          {legalPage ? (
            <LegalPage type={legalPage} />
          ) : path === '/primeiros-passos' ? (
            <GettingStartedPage />
          ) : !isHome ? (
            <NotFound />
          ) : (
            <main>
              <HeroSection />
              <HowItWorksSection />
              <FeaturesSection />
              <ComparisonSection />
              <MultiEngineShowcase />
              <ProofSections />
              <DelayedStandbySection />
              <HomeInstallSection />
              <OpenSourceSection />
              <FAQSection />
              <CTASection />
            </main>
          )}
        </Suspense>
        <Footer />
      </div>
    </div>
  );
}
