using System;
using System.Collections.Generic;
using UnityEngine;

/* ════════════════════════════════════════════════════════════════════
 *  NNEvaluator.cs — ★方案二B新增：蒸馏神经网络评估器
 *
 *  原理（教师-学生蒸馏）：
 *  - 教师：Pikafish（开源最强象棋引擎）对大量局面打分（厘兵 cp）。
 *  - 学生：一个小 MLP（90 → 128 → 64 → 32 → 1），结构复用项目里已有的
 *    SimpleNeuralNetwork 编码方案（90 维棋盘编码）。
 *  - 离线训练后把权重导出为 nn_weights.json，放进 Assets/StreamingAssets/。
 *  - 运行时本类加载权重做前向推理，输出“红方视角的厘兵分”。
 *    AI 的 EvaluateBoard 把网络分与规则分按权重混合；权重文件缺失时
 *    自动回退纯规则评估，行为与旧版完全一致。
 *
 *  训练管线见 _check/nn_distill/（gen_positions / label_positions / train_nn）。
 * ════════════════════════════════════════════════════════════════════ */
public static class NNEvaluator
{
    private const int InputSize = 90;
    /// <summary>训练时标签做了 cp/600 的线性缩放，推理时乘回厘兵。</summary>
    private const float CpScale = 1200f;

    private static float[][] layerWeights;   // [层][输出×输入] 行优先
    private static float[][] layerBiases;    // [层][输出]
    private static int[] layerCols;          // 每层输入维度
    private static int[] layerRows;          // 每层输出维度
    private static volatile bool loadAttempted;
    private static readonly object loadLock = new object();

    /// <summary>权重文件是否已成功加载（后台线程安全）。</summary>
    public static bool IsAvailable
    {
        get { return TryLoad(); }
    }

    private static bool TryLoad()
    {
        if (loadAttempted && layerWeights != null) return true;
        if (loadAttempted && layerWeights == null) return false;

        lock (loadLock)
        {
            if (loadAttempted) return layerWeights != null;
            loadAttempted = true;

            try
            {
                string path = System.IO.Path.Combine(Application.streamingAssetsPath, "nn_weights.json");
                if (!System.IO.File.Exists(path))
                {
                    Debug.LogWarning("[NNEvaluator] 未找到 nn_weights.json，AI 使用纯规则评估。请运行 _check/nn_distill 训练管线生成。");
                    return false;
                }

                NNWeightsData data = JsonUtility.FromJson<NNWeightsData>(System.IO.File.ReadAllText(path));
                if (data == null || data.layers == null || data.layers.Count == 0)
                {
                    Debug.LogWarning("[NNEvaluator] nn_weights.json 内容无效，使用纯规则评估。");
                    return false;
                }

                int n = data.layers.Count;
                layerWeights = new float[n][];
                layerBiases = new float[n][];
                layerCols = new int[n];
                layerRows = new int[n];

                for (int i = 0; i < n; i++)
                {
                    NNLayerData L = data.layers[i];
                    if (L.w == null || L.b == null || L.w.Count != L.rows * L.cols || L.b.Count != L.rows)
                    {
                        Debug.LogWarning($"[NNEvaluator] 第 {i} 层维度不匹配，使用纯规则评估。");
                        layerWeights = null;
                        return false;
                    }
                    layerRows[i] = L.rows;
                    layerCols[i] = L.cols;
                    layerWeights[i] = L.w.ToArray();
                    layerBiases[i] = L.b.ToArray();
                }

                Debug.Log($"[NNEvaluator] 蒸馏网络加载成功（{n} 层，teacher={data.teacher}），评估=规则×{1f - NNEvalWeight:P0}+网络×{NNEvalWeight:P0}");
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[NNEvaluator] 加载 nn_weights.json 失败: " + e.Message);
                layerWeights = null;
                return false;
            }
        }
    }

    /// <summary>网络分与规则分的混合权重（0~1）。0 = 纯规则。</summary>
    public const float NNEvalWeight = 0.35f;

    /// <summary>
    /// 前向推理：返回红方视角的评估分（厘兵）。
    /// 编码方式与 SimpleNeuralNetwork.EncodeBoardState 完全一致：
    /// 90 维，index = 行y*9 + 列x，红子为正、黑子为负。
    /// </summary>
    public static float EvaluatePositionRedCp()
    {
        float[] input = new float[InputSize];
        var array = ChessManager.ChessArray;
        for (int i = 0; i < array.Length; i++)
        {
            ChessManager.Chess c = array[i];
            if (c == null || c.Is_Dead) continue;

            int x = ToolManager.ChangeToLineX(c.Vec_X);
            int y = ToolManager.ChangeToLineY(c.Vec_Y);
            if (x < 0 || x > 8 || y < 0 || y > 9) continue;

            input[y * 9 + x] = c.Is_Red ? GetPieceEncodingValue(c.Type) : -GetPieceEncodingValue(c.Type);
        }

        float[] current = input;
        for (int l = 0; l < layerWeights.Length; l++)
        {
            int rows = layerRows[l], cols = layerCols[l];
            float[] w = layerWeights[l], b = layerBiases[l];
            float[] next = new float[rows];

            for (int j = 0; j < rows; j++)
            {
                float sum = b[j];
                int baseIdx = j * cols;
                for (int i = 0; i < cols; i++)
                    sum += w[baseIdx + i] * current[i];

                // 隐藏层 ReLU，输出层线性（训练时即线性输出）
                next[j] = (l < layerWeights.Length - 1) ? (sum > 0f ? sum : 0f) : sum;
            }
            current = next;
        }

        return current[0] * CpScale;
    }

    /// <summary>棋子编码值（与 SimpleNeuralNetwork.GetPieceEncodingValue 保持一致）。</summary>
    private static float GetPieceEncodingValue(ChessManager.Chess.ChessType type)
    {
        switch (type)
        {
            case ChessManager.Chess.ChessType.帅: return 1.0f;
            case ChessManager.Chess.ChessType.车: return 0.9f;
            case ChessManager.Chess.ChessType.炮: return 0.7f;
            case ChessManager.Chess.ChessType.马: return 0.6f;
            case ChessManager.Chess.ChessType.象: return 0.3f;
            case ChessManager.Chess.ChessType.士: return 0.3f;
            case ChessManager.Chess.ChessType.卒: return 0.2f;
            default: return 0f;
        }
    }

    // ---------- JSON 结构（JsonUtility 需要 [Serializable]） ----------
    // 这些字段由 JsonUtility 通过反射赋值，编译器看不到赋值语句，屏蔽 CS0649。
#pragma warning disable 0649
    [Serializable]
    private class NNLayerData
    {
        public int rows;
        public int cols;
        public List<float> w;   // rows*cols，行优先
        public List<float> b;
    }

    [Serializable]
    private class NNWeightsData
    {
        public string teacher;
        public int trained_on;
        public List<NNLayerData> layers;
    }
}
#pragma warning restore 0649
