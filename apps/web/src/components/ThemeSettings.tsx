import { t } from '../lib/i18n';
import { useState, useEffect } from "react";
import { Card, CardContent, CardHeader, CardTitle } from "./ui/Card";
import { Button } from "./ui/Button";
import { Palette, Loader2 } from "lucide-react";
import { api } from "../lib/api";
import { useToast } from "../contexts/ToastContext";
import { applyThemeColor } from "./ThemeLoader";

export function ThemeSettings() {
  const [hue, setHue] = useState<number>(269);
  const [saturation, setSaturation] = useState<number>(0.27);
  const [isLoading, setIsLoading] = useState(true);
  const [isSaving, setIsSaving] = useState(false);
  const { success, error } = useToast();

  useEffect(() => {
    api.get("/theme")
      .then((res) => {
        if (res.data && res.data.hue !== null) {
          setHue(res.data.hue);
          setSaturation(res.data.saturation);
        }
      })
      .finally(() => setIsLoading(false));
  }, []);

  const handlePreview = (h: number, s: number) => {
    setHue(h);
    setSaturation(s);
    applyThemeColor(h, s);
  };

  const handleSave = async () => {
    setIsSaving(true);
    try {
      await api.put("/theme", { hue, saturation });
      success(t("Tema atualizado"), t("As cores foram salvas com sucesso!"));
    } catch {
      error(t("Erro ao salvar"), t("Não foi possível atualizar as cores do tema."));
    } finally {
      setIsSaving(false);
    }
  };

  const handleReset = () => {
    handlePreview(269, 0.27);
  };

  if (isLoading) return <div>{t("Carregando cores...")}</div>;

  return (
    <Card>
      <CardHeader>
        <div className="flex items-center gap-2">
          <Palette className="h-5 w-5 text-primary-400" />
          <CardTitle>{t("Aparência (White-Label)")}</CardTitle>
        </div>
      </CardHeader>
      <CardContent className="space-y-6">
        <p className="text-sm text-slate-400">{t("Personalize as cores primárias do painel para combinar com a identidade visual da sua marca. As cores de status (sucesso, erro) são mantidas globalmente por segurança.")}</p>

        <div className="space-y-4 max-w-md">
          <div className="space-y-2">
            <label className="text-xs font-semibold text-slate-200">{t("Matiz (Hue):")} {Math.round(hue)}</label>
            <input
              type="range"
              min="0"
              max="360"
              step="1"
              value={hue}
              onChange={(e) => handlePreview(Number(e.target.value), saturation)}
              className="w-full accent-primary-500"
            />
            <div className="h-2 w-full rounded-full" style={{ background: 'linear-gradient(to right, #f00, #ff0, #0f0, #0ff, #00f, #f0f, #f00)' }}></div>
          </div>

          <div className="space-y-2">
            <label className="text-xs font-semibold text-slate-200">{t("Saturação:")} {Math.round(saturation * 100)}%</label>
            <input
              type="range"
              min="0"
              max="0.4"
              step="0.01"
              value={saturation}
              onChange={(e) => handlePreview(hue, Number(e.target.value))}
              className="w-full accent-primary-500"
            />
          </div>

          <div className="flex items-center gap-4 pt-4">
            <div className="h-10 w-10 rounded-full bg-primary-500 ring-2 ring-primary-500/20 shadow-lg shadow-primary-500/30"></div>
            <div className="flex-1 flex gap-2">
              <Button onClick={handleSave} disabled={isSaving} className="flex-1">
                {isSaving ? <Loader2 className="h-4 w-4 animate-spin" /> : t("Salvar Cores")}
              </Button>
              <Button onClick={handleReset} variant="secondary" type="button">{t("Restaurar")}</Button>
            </div>
          </div>
        </div>
      </CardContent>
    </Card>
  );
}
