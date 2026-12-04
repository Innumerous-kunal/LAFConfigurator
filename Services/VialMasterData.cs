using System.Collections.Generic;

namespace LAFConfigurator.Models
{
    public static class VialMasterData
    {
        public static readonly List<VialSelectionModel> StandardVials =
            new List<VialSelectionModel>
            {
                new VialSelectionModel
                {
                    Size = "2 ml",
                    Type = "Tubular",
                    BodyDia = 16,
                    NeckDia = 13,
                    ShoulderHeight = 6,
                    TotalHeight = 35
                },

                new VialSelectionModel
                {
                    Size = "5 ml",
                    Type = "Tubular",
                    BodyDia = 22,
                    NeckDia = 20,
                    ShoulderHeight = 8,
                    TotalHeight = 50
                },

                new VialSelectionModel
                {
                    Size = "7.5 ml",
                    Type = "Tubular",
                    BodyDia = 23,
                    NeckDia = 20,
                    ShoulderHeight = 8,
                    TotalHeight = 55
                },

                new VialSelectionModel
                {
                    Size = "10 ml",
                    Type = "Tubular",
                    BodyDia = 24,
                    NeckDia = 20,
                    ShoulderHeight = 24,
                    TotalHeight = 40
                },

                new VialSelectionModel
                {
                    Size = "15 ml",
                    Type = "Tubular",
                    BodyDia = 26,
                    NeckDia = 20,
                    ShoulderHeight = 44,
                    TotalHeight = 58
                },

                new VialSelectionModel
                {
                    Size = "20 ml",
                    Type = "Tubular",
                    BodyDia = 32,
                    NeckDia = 20,
                    ShoulderHeight = 36,
                    TotalHeight = 58
                },

                new VialSelectionModel
                {
                    Size = "30 ml",
                    Type = "Tubular",
                    BodyDia = 35,
                    NeckDia = 20,
                    ShoulderHeight = 55,
                    TotalHeight = 75
                },

                new VialSelectionModel
                {
                    Size = "50 ml",
                    Type = "Tubular",
                    BodyDia = 42,
                    NeckDia = 20,
                    ShoulderHeight = 47,
                    TotalHeight = 73
                },

                new VialSelectionModel
                {
                    Size = "100 ml",
                    Type = "Tubular",
                    BodyDia = 52,
                    NeckDia = 20,
                    ShoulderHeight = 70,
                    TotalHeight = 105
                },

                new VialSelectionModel
                {
                    Size = "250 ml",
                    Type = "Tubular",
                    BodyDia = 65,
                    NeckDia = 28,
                    ShoulderHeight = 85,
                    TotalHeight = 135
                }
            };
    }
}