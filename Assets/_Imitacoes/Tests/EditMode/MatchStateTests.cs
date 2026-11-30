using System.Collections.Generic;
using System.Linq;
using Imitacoes.Config;
using Imitacoes.Game;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Imitacoes.Tests
{
    /// <summary>
    /// Regras da partida (sem Unity rodando): ordem de Mestre e imitadores, pontuação do Mestre,
    /// totais, ranking, prêmios e sorteio reproduzível com semente.
    /// </summary>
    public sealed class MatchStateTests
    {
        private readonly List<PlayerConfig> created = new List<PlayerConfig>();

        [TearDown]
        public void TearDown()
        {
            foreach (PlayerConfig p in created) Object.DestroyImmediate(p);
            created.Clear();
        }

        // ------------------------------------------------------------------ Ordem

        [Test]
        public void UmaRodadaPorJogador_MestreEmOrdem()
        {
            MatchState match = Start(4);
            Assert.AreEqual(4, match.RoundCount);
            for (int round = 0; round < 4; round++)
            {
                match.BeginRound();
                Assert.AreEqual(round + 1, match.Master.PlayerNumber);
                if (round < 3) match.NextRound();
            }
            Assert.IsFalse(match.HasNextRound);
        }

        [Test]
        public void Imitadores_EmRodaAPartirDoSeguinte()
        {
            MatchState match = Start(4);
            match.BeginRound();
            match.NextRound(); // Mestre = jogador 2
            match.BeginRound();
            CollectionAssert.AreEqual(new[] { 3, 4, 1 }, match.Imitators.Select(p => p.PlayerNumber).ToArray());

            match.NextRound();
            match.NextRound(); // Mestre = jogador 4
            match.BeginRound();
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, match.Imitators.Select(p => p.PlayerNumber).ToArray());
        }

        [Test]
        public void VezDoMestreDepoisImitadores()
        {
            MatchState match = Start(3);
            match.BeginRound();
            Assert.IsTrue(match.IsMasterTurn);
            Assert.AreSame(match.Master, match.CurrentPerformer);

            match.BeginImitators();
            Assert.AreEqual(2, match.CurrentPerformer.PlayerNumber);
            Assert.IsTrue(match.AdvanceImitator());
            Assert.AreEqual(3, match.CurrentPerformer.PlayerNumber);
            Assert.IsFalse(match.AdvanceImitator());
            Assert.IsNull(match.CurrentImitator);
        }

        // ------------------------------------------------------------------ Pontuação

        [Test]
        public void Mestre_RecebeDezPorCentoDaSoma()
        {
            MatchState match = Start(4);
            match.BeginRound();
            match.SetImitatorScore(match.Imitators[0], 80f);
            match.SetImitatorScore(match.Imitators[1], 60f);
            match.SetImitatorScore(match.Imitators[2], 40f);
            match.FinishRound(MasterScoringRule.SumOfImitators, 0.1f);

            Assert.AreEqual(18f, match.GetTotal(match.Master)); // (80+60+40) × 0,1
            Assert.AreEqual(80f, match.GetTotal(match.Imitators[0]));
        }

        [Test]
        public void Mestre_MediaEMelhor()
        {
            MatchState a = Start(3);
            a.BeginRound();
            a.SetImitatorScore(a.Imitators[0], 90f);
            a.SetImitatorScore(a.Imitators[1], 30f);
            a.FinishRound(MasterScoringRule.AverageOfImitators, 1f);
            Assert.AreEqual(60f, a.GetTotal(a.Master));

            MatchState b = Start(3);
            b.BeginRound();
            b.SetImitatorScore(b.Imitators[0], 90f);
            b.SetImitatorScore(b.Imitators[1], 30f);
            b.FinishRound(MasterScoringRule.BestImitator, 0.5f);
            Assert.AreEqual(45f, b.GetTotal(b.Master));
        }

        [Test]
        public void TotaisSomamEntreRodadas_ERankingOrdena()
        {
            MatchState match = Start(2);
            match.BeginRound();                                  // Mestre 1, imita 2
            match.SetImitatorScore(match.Imitators[0], 70f);
            match.FinishRound(MasterScoringRule.SumOfImitators, 0.1f);
            match.NextRound();
            match.BeginRound();                                  // Mestre 2, imita 1
            match.SetImitatorScore(match.Imitators[0], 50f);
            match.FinishRound(MasterScoringRule.SumOfImitators, 0.1f);

            Assert.AreEqual(57f, match.GetTotal(match.Players[0])); // 7 + 50
            Assert.AreEqual(75f, match.GetTotal(match.Players[1])); // 70 + 5
            Assert.AreEqual(2, match.GetRanking()[0].Player.PlayerNumber);
            Assert.AreSame(match.Players[1], match.SoleLeader);
        }

        [Test]
        public void EmpateNoTopo_SemLiderUnico()
        {
            MatchState match = Start(3);
            match.BeginRound();
            match.SetImitatorScore(match.Imitators[0], 50f);
            match.SetImitatorScore(match.Imitators[1], 50f);
            match.FinishRound(MasterScoringRule.SumOfImitators, 0f);

            Assert.IsNull(match.SoleLeader);
            Assert.IsTrue(match.IsLeader(match.Imitators[0]));
            Assert.IsTrue(match.IsLeader(match.Imitators[1]));
            Assert.IsFalse(match.IsLeader(match.Master));
        }

        [Test]
        public void ImitadorPulado_ContaZeroMasNaoEntraNosPremios()
        {
            MatchState match = Start(3);
            match.BeginRound();
            match.SetImitatorScore(match.Imitators[0], 0f, skipped: true);
            match.SetImitatorScore(match.Imitators[1], 85f);
            match.FinishRound(MasterScoringRule.SumOfImitators, 0.1f);

            List<MatchState.Award> awards = match.GetAwards();
            Assert.AreEqual("Mais parecido", awards[0].Title);
            Assert.AreSame(match.Imitators[1], awards[0].Player);
            Assert.IsFalse(awards.Any(a => a.Title == "Mais criativo"), "O pulado não pode ganhar 'Mais criativo'.");
        }

        // ------------------------------------------------------------------ Sorteio

        [Test]
        public void MesmaSemente_MesmosTemasERegras()
        {
            string[] Sequence()
            {
                MatchState m = Start(4, seed: 1234, surprise: true);
                var result = new List<string>();
                for (int r = 0; r < 4; r++)
                {
                    m.BeginRound();
                    result.Add(m.ThemeLine);
                    if (m.HasNextRound) m.NextRound();
                }
                return result.ToArray();
            }

            CollectionAssert.AreEqual(Sequence(), Sequence());
        }

        [Test]
        public void TemasNaoRepetemNaPartida()
        {
            MatchState match = Start(4, seed: 7);
            var seen = new HashSet<string>();
            for (int r = 0; r < 4; r++)
            {
                Assert.IsTrue(seen.Add(match.BeginRound().id), "Tema repetido antes de acabar o baralho.");
                if (match.HasNextRound) match.NextRound();
            }
        }

        [Test]
        public void MenosDeDoisJogadores_Erro()
        {
            Assert.Throws<System.ArgumentException>(() => new MatchState().StartMatch(Players(1), Themes()));
        }

        // ------------------------------------------------------------------ Auxiliares

        private MatchState Start(int players, int seed = 42, bool surprise = false)
        {
            var match = new MatchState { SurpriseMode = surprise };
            match.StartMatch(Players(players), Themes(), seed);
            return match;
        }

        private List<PlayerConfig> Players(int count)
        {
            var list = new List<PlayerConfig>();
            for (int n = 1; n <= count; n++)
            {
                var p = ScriptableObject.CreateInstance<PlayerConfig>();
                var so = new SerializedObject(p);
                so.FindProperty("playerNumber").intValue = n;
                so.FindProperty("displayName").stringValue = $"Jogador {n}";
                so.ApplyModifiedPropertiesWithoutUndo();
                created.Add(p);
                list.Add(p);
            }
            return list;
        }

        private static List<ThemeEntry> Themes()
        {
            var list = new List<ThemeEntry>();
            foreach (string id in new[] { "robo", "galinha", "surfista", "bailarina", "zumbi", "ninja" })
                list.Add(new ThemeEntry { id = id, displayText = "Imite " + id, enabled = true });
            return list;
        }
    }
}
